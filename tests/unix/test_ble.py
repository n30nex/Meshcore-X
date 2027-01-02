"""Offline tests for the Linux BLE helper. No adapter, BlueZ or Bleak required."""
import asyncio
import base64
import importlib.util
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import AsyncMock, MagicMock, patch


spec = importlib.util.spec_from_file_location("ble", Path(__file__).resolve().parents[2] / "packaging/unix/ble.py")
ble = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ble)


class FakeCompanion(unittest.IsolatedAsyncioTestCase):
    async def exchange(self, tx, rx, data):
        client = MagicMock()
        client.__aenter__.return_value = client
        client.start_notify = AsyncMock()
        client.write_gatt_char = AsyncMock()
        service = client.services.get_service.return_value
        service.get_characteristic.side_effect = {ble.WRITE: tx, ble.NOTIFY: rx}.get
        module = SimpleNamespace(BleakScanner=None, BleakClient=lambda *args, **kwargs: client)
        reader = asyncio.StreamReader()
        reader.feed_data(base64.b64encode(data) + b"\n")
        reader.feed_eof()
        with patch.dict("sys.modules", bleak=module), patch.object(ble, "emit") as events:
            await ble.run(["connect", "AA:BB:CC:DD:EE:FF"], reader)
        return client, [call.args[0] for call in events.call_args_list]

    def test_explicit_pairing_refusals_stop_but_unrelated_failures_can_retry(self):
        class DBusFailure(Exception):
            def __init__(self, name):
                self.dbus_error = "org.bluez.Error." + name

        class ProtocolFailure(Exception):
            def __init__(self, code):
                self.code = SimpleNamespace(value=code)

        with patch.dict("sys.modules", {"bleak.exc": SimpleNamespace(BleakGATTProtocolError=ProtocolFailure)}):
            for code in (5, 8, 12, 15):
                self.assertTrue(ble.pairing_denied(ProtocolFailure(code)))
            for code in (1, 3, 13, 14, 17):
                self.assertFalse(ble.pairing_denied(ProtocolFailure(code)))
        with patch.dict("sys.modules", {"bleak.exc": None}):
            for name in ("AuthenticationCanceled", "AuthenticationRejected", "AuthenticationFailed", "NotAuthorized"):
                with patch.object(ble, "emit") as events:
                    ble.report_failure(DBusFailure(name))
                    self.assertEqual(events.call_args.kwargs.get("reason"), "pairing")
            for exc in (DBusFailure("AuthenticationTimeout"), DBusFailure("Failed"),
                        TimeoutError("AuthenticationFailed"), ProtocolFailure(5)):
                with patch.object(ble, "emit") as events:
                    ble.report_failure(exc)
                    self.assertNotIn("reason", events.call_args.kwargs)

    async def test_indications_and_acknowledged_writes_share_one_service(self):
        tx = SimpleNamespace(properties=["write"])
        rx = SimpleNamespace(properties=["indicate"])
        frame = bytes(range(190))
        client, events = await self.exchange(tx, rx, frame)
        self.assertEqual(events, ["ready", "sent"])
        self.assertIs(client.start_notify.await_args.args[0], rx)
        client.write_gatt_char.assert_awaited_once_with(tx, frame, response=True)

    async def test_no_ready_without_both_uart_channels(self):
        for tx, rx in ((None, ["notify"]), (["write"], None), (["read"], ["notify"]), (["write"], ["read"])):
            client, events = await self.exchange(tx and SimpleNamespace(properties=tx),
                                                 rx and SimpleNamespace(properties=rx), b"test")
            self.assertEqual(events, ["error"])
            client.start_notify.assert_not_awaited()
            client.write_gatt_char.assert_not_awaited()

    async def test_delayed_mtu_keeps_packet_intact(self):
        tx = SimpleNamespace(properties=["write-without-response"], max_write_without_response_size=20)
        rx = SimpleNamespace(properties=["notify"])
        asyncio.get_running_loop().call_later(0.05, setattr, tx, "max_write_without_response_size", 244)
        frame = bytes(range(190))
        client, events = await self.exchange(tx, rx, frame)
        self.assertEqual(events, ["ready", "sent"])
        client.write_gatt_char.assert_awaited_once_with(tx, frame, response=False)

    async def test_never_split_or_truncate_an_oversized_unacknowledged_write(self):
        tx = SimpleNamespace(properties=["write-without-response"], max_write_without_response_size=20)
        rx = SimpleNamespace(properties=["notify"])
        client, events = await self.exchange(tx, rx, bytes(range(21)))
        self.assertEqual(events, ["ready", "error"])
        client.write_gatt_char.assert_not_awaited()


if __name__ == "__main__":
    unittest.main()
