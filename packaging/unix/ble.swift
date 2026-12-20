// MeshCore-XCAN's macOS BLE bridge. CoreBluetooth owns the pairing prompt
// and identifies each peripheral by a UUID local to this Mac.
import CoreBluetooth
import Darwin
import Foundation

private func emit(_ event: [String: Any]) {
    guard var bytes = try? JSONSerialization.data(withJSONObject: event) else { exit(EXIT_FAILURE) }
    bytes.append(0x0a)
    FileHandle.standardOutput.write(bytes)
}

private func fail(_ message: String) -> Never {
    emit(["event": "error", "message": message])
    exit(EXIT_FAILURE)
}

// All state, BLE calls and output are serialized on the main queue.
private final class Bridge: NSObject, CBCentralManagerDelegate, CBPeripheralDelegate {
    private let uart = CBUUID(string: "6E400001-B5A3-F393-E0A9-E50E24DCCA9E")
    private let tx = CBUUID(string: "6E400002-B5A3-F393-E0A9-E50E24DCCA9E")
    private let rx = CBUUID(string: "6E400003-B5A3-F393-E0A9-E50E24DCCA9E")
    private let target: UUID?
    private var manager: CBCentralManager?
    private var radio: CBPeripheral?
    private var writer: CBCharacteristic?
    private var subscribed = false
    private var awaitingResponse = false
    private var queue: [Data] = []

    init(target: UUID?) {
        self.target = target
        super.init()
    }

    func run() -> Never {
        manager = CBCentralManager(delegate: self, queue: .main)
        DispatchQueue.global(qos: .userInitiated).async {
            while let line = readLine() {
                DispatchQueue.main.sync { self.enqueue(line) }
            }
            // EOF also cancels a scan or a connection still waiting for pairing.
            DispatchQueue.main.async {
                if self.manager?.isScanning == true { self.manager?.stopScan() }
                if let radio = self.radio { self.manager?.cancelPeripheralConnection(radio) }
                exit(EXIT_SUCCESS)
            }
        }
        dispatchMain()
    }

    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        switch central.state {
        case .unknown: return
        case .poweredOff: fail("Turn on Bluetooth in System Settings and try again.")
        case .unauthorized: fail("Allow MeshCore-XCAN in System Settings → Privacy & Security → Bluetooth.")
        case .unsupported: fail("This Mac does not support Bluetooth LE.")
        case .resetting: fail("Bluetooth is restarting. Try again in a moment.")
        case .poweredOn: break
        @unknown default: fail("Bluetooth is unavailable.")
        }
        guard radio == nil, !central.isScanning else { return }
        if let target = target, let known = central.retrievePeripherals(withIdentifiers: [target]).first {
            connect(central, known)
        } else {
            // Some companions advertise the MeshCore name without a service UUID.
            central.scanForPeripherals(withServices: nil, options: [CBCentralManagerScanOptionAllowDuplicatesKey: true])
        }
    }

    func centralManager(_ central: CBCentralManager, didDiscover peripheral: CBPeripheral,
                        advertisementData: [String: Any], rssi RSSI: NSNumber) {
        if let target = target {
            if radio == nil, peripheral.identifier == target { connect(central, peripheral) }
            return
        }
        let name = advertisementData[CBAdvertisementDataLocalNameKey] as? String ?? peripheral.name ?? ""
        let services = advertisementData[CBAdvertisementDataServiceUUIDsKey] as? [CBUUID] ?? []
        guard name.localizedCaseInsensitiveContains("MeshCore") || services.contains(uart) else { return }
        emit(["event": "device", "address": peripheral.identifier.uuidString,
              "name": name.isEmpty ? "MeshCore" : name, "rssi": RSSI])
    }

    private func connect(_ central: CBCentralManager, _ peripheral: CBPeripheral) {
        if central.isScanning { central.stopScan() }
        radio = peripheral
        peripheral.delegate = self
        central.connect(peripheral, options: nil)
    }

    func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        fail("Could not connect. Check that the radio is nearby and disconnected from other apps.")
    }

    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        fail("The Bluetooth radio disconnected.")
    }

    func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        peripheral.discoverServices([uart])
    }

    func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard error == nil, let service = peripheral.services?.first(where: { $0.uuid == uart })
        else { fail("Could not find the MeshCore companion service on this radio.") }
        peripheral.discoverCharacteristics([tx, rx], for: service)
    }

    func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        guard error == nil, let characteristics = service.characteristics,
              let output = characteristics.first(where: { $0.uuid == tx }),
              let input = characteristics.first(where: { $0.uuid == rx }),
              output.properties.contains(.write) || output.properties.contains(.writeWithoutResponse),
              input.properties.contains(.notify) || input.properties.contains(.indicate)
        else { fail("This radio does not provide the expected MeshCore Bluetooth channels.") }
        writer = output
        peripheral.setNotifyValue(true, for: input)
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateNotificationStateFor characteristic: CBCharacteristic, error: Error?) {
        guard characteristic.uuid == rx, error == nil, characteristic.isNotifying
        else { fail("Could not enable radio notifications. Check Bluetooth pairing in System Settings.") }
        if !subscribed {
            subscribed = true
            emit(["event": "ready"])
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        guard characteristic.uuid == rx else { return }
        guard error == nil, let packet = characteristic.value else { fail("Could not read the radio packet.") }
        emit(["event": "rx", "data": packet.base64EncodedString()])
    }

    private func enqueue(_ line: String) {
        guard subscribed, queue.count < 16, let packet = Data(base64Encoded: line), !packet.isEmpty
        else { fail("The Bluetooth bridge could not accept a packet.") }
        queue.append(packet)
        flushWrites()
    }

    private func flushWrites() {
        guard let peripheral = radio, let output = writer, !awaitingResponse else { return }
        let mode: CBCharacteristicWriteType = output.properties.contains(.write) ? .withResponse : .withoutResponse
        while let packet = queue.first {
            // Each Nordic UART write must contain exactly one complete MeshCore frame.
            guard packet.count <= peripheral.maximumWriteValueLength(for: mode)
            else { fail("The radio packet is too large for this Bluetooth connection.") }
            if mode == .withoutResponse && !peripheral.canSendWriteWithoutResponse { return }
            queue.removeFirst()
            awaitingResponse = mode == .withResponse
            peripheral.writeValue(packet, for: output, type: mode)
            if awaitingResponse { return }
            emit(["event": "sent"])
        }
    }

    func peripheralIsReady(toSendWriteWithoutResponse peripheral: CBPeripheral) {
        flushWrites()
    }

    func peripheral(_ peripheral: CBPeripheral, didWriteValueFor characteristic: CBCharacteristic, error: Error?) {
        guard error == nil, characteristic.uuid == tx, awaitingResponse
        else { fail("Could not write to the radio. Check Bluetooth pairing in System Settings.") }
        awaitingResponse = false
        emit(["event": "sent"])
        flushWrites()
    }

    func peripheral(_ peripheral: CBPeripheral, didModifyServices invalidatedServices: [CBService]) {
        if invalidatedServices.contains(where: { $0.uuid == uart }) {
            fail("The radio service changed. Please reconnect.")
        }
    }
}

let args = CommandLine.arguments
if args.count == 2, args[1] == "scan" {
    Bridge(target: nil).run()
} else if args.count == 3, args[1] == "connect", let target = UUID(uuidString: args[2]) {
    Bridge(target: target).run()
} else {
    fail("Select a nearby MeshCore radio and try again.")
}
