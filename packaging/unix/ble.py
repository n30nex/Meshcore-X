"""BlueZ via the distribution's python3-bleak. No network listener or on-disk traffic."""
import asyncio
import base64
import json
import re
import sys

SERVICE = "6e400001-b5a3-f393-e0a9-e50e24dcca9e"
WRITE = "6e400002-b5a3-f393-e0a9-e50e24dcca9e"
NOTIFY = "6e400003-b5a3-f393-e0a9-e50e24dcca9e"


def emit(event, **values):
    print(json.dumps(dict(event=event, **values)), flush=True)


def pairing_denied(error):
    # Only typed access failures stop reconnect. In particular, BlueZ's
    # AuthenticationTimeout and a generic Failed are still retryable.
    if getattr(error, "dbus_error", None) in (
            "org.bluez.Error.AuthenticationCanceled", "org.bluez.Error.AuthenticationRejected",
            "org.bluez.Error.AuthenticationFailed", "org.bluez.Error.NotAuthorized"):
        return True
    try:
        from bleak.exc import BleakGATTProtocolError
    except ImportError:  # Distro versions before Bleak 3
        return False
    if not isinstance(error, BleakGATTProtocolError):
        return False
    # ATT authentication, authorization, key length and encryption.
    return getattr(error.code, "value", error.code) in (0x05, 0x08, 0x0C, 0x0F)


def report_failure(error):
    if pairing_denied(error):
        emit("error", reason="pairing", message="Check Bluetooth permissions and pairing in system settings.")
    else:
        emit("error", message="Check Bluetooth is on and the radio is free. Pair in system Bluetooth settings if prompted, then retry.")


def found(device, advertisement):
    name = advertisement.local_name or device.name or ""
    if "meshcore" in name.lower() or SERVICE in advertisement.service_uuids:
        emit("device", address=device.address, name=name or "MeshCore", rssi=advertisement.rssi)


async def run(args, reader):
    from bleak import BleakClient, BleakScanner

    if args == ["scan"]:
        async with BleakScanner(detection_callback=found):
            await reader.read()  # EOF cancels discovery.
        return
    if len(args) != 2 or args[0] != "connect" or not re.fullmatch(r"(?:[0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}", args[1]):
        raise ValueError("Invalid Bluetooth address")

    def receive(_, payload):
        emit("rx", data=base64.b64encode(payload).decode("ascii"))

    async with BleakClient(args[1], disconnected_callback=lambda _: reader.feed_eof(), timeout=25) as client:
        service = client.services.get_service(SERVICE)
        if service is None:
            emit("error", message="Select a MeshCore companion running Bluetooth firmware.")
            return
        tx = service.get_characteristic(WRITE)
        rx = service.get_characteristic(NOTIFY)
        if (tx is None or not {"write", "write-without-response"}.intersection(tx.properties) or
                rx is None or not {"notify", "indicate"}.intersection(rx.properties)):
            emit("error", message="Check the companion BLE firmware. The UART channels are unavailable.")
            return
        await client.start_notify(rx, receive)
        emit("ready")
        acknowledged = "write" in tx.properties
        while line := await reader.readline():
            data = base64.b64decode(line.strip(), validate=True)
            # MeshCore expects one complete frame per write. Some BlueZ versions
            # report the initial 20-byte limit briefly while negotiating the MTU.
            if not acknowledged and len(data) > getattr(tx, "max_write_without_response_size", 20):
                for _ in range(10):
                    await asyncio.sleep(0.1)
                    if len(data) <= getattr(tx, "max_write_without_response_size", 20):
                        break
                else:
                    emit("error", message="This Bluetooth link cannot fit the packet. Check BlueZ and reconnect.")
                    return
            await client.write_gatt_char(tx, data, response=acknowledged)
            emit("sent")


async def main():
    reader = asyncio.StreamReader(limit=4096)
    pipe, _ = await asyncio.get_running_loop().connect_read_pipe(
        lambda: asyncio.StreamReaderProtocol(reader), sys.stdin.buffer)
    try:
        await run(sys.argv[1:], reader)
    finally:
        pipe.close()


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except ImportError:
        emit("error", message="Install python3-bleak and BlueZ to use Bluetooth on Linux.")
        sys.exit(1)
    except Exception as error:
        report_failure(error)
        sys.exit(1)
