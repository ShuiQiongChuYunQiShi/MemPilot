"""Offline tests for tools/etw-traffic-spike.py (v0.81 pre-work).

Run from the repository root:
    python -m unittest discover -s tools/tests -p "test_etw_traffic_spike.py"

No real ETW session: every test feeds synthetic tracerpt XML/logman text.
"""
import datetime
import importlib.util
import sys
import unittest
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("etw_traffic_spike", TOOLS_DIR / "etw-traffic-spike.py")
spike = importlib.util.module_from_spec(_spec)
sys.modules["etw_traffic_spike"] = spike
_spec.loader.exec_module(spike)

SAMPLE_XML = """<Events>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<Provider Guid="{9e814aad-3204-11d2-9a82-006008a86939}" />
\t\t<EventID>0</EventID>
\t\t<Task>0</Task>
\t\t<Keywords>0x0</Keywords>
\t\t<TimeCreated SystemTime="2026-12-22T10:00:00.0000000Z" />
\t</System>
\t<EventData>
\t\t<Data Name="EventsLost">       3</Data>
\t\t<Data Name="BuffersWritten">   10</Data>
\t</EventData>
</Event>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<EventID>10</EventID>
\t\t<Task>10</Task>
\t\t<Keywords>0x8000000000000010</Keywords>
\t\t<TimeCreated SystemTime="2026-12-22T10:00:01.0000000Z" />
\t</System>
\t<EventData>
\t\t<Data Name="PID">   100</Data>
\t\t<Data Name="size">    10</Data>
\t\t<Data Name="daddr">1.1.1.1</Data>
\t\t<Data Name="saddr">192.168.3.2</Data>
\t\t<Data Name="dport">443</Data>
\t\t<Data Name="sport">5000</Data>
\t</EventData>
</Event>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<EventID>11</EventID>
\t\t<Task>10</Task>
\t\t<Keywords>0x8000000000000010</Keywords>
\t\t<TimeCreated SystemTime="2026-12-22T10:00:02.0000000Z" />
\t</System>
\t<EventData>
\t\t<Data Name="PID">   100</Data>
\t\t<Data Name="size">    20</Data>
\t\t<Data Name="daddr">1.1.1.1</Data>
\t\t<Data Name="saddr">192.168.3.2</Data>
\t\t<Data Name="dport">443</Data>
\t\t<Data Name="sport">5000</Data>
\t</EventData>
</Event>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<EventID>18</EventID>
\t\t<Task>10</Task>
\t\t<Keywords>0x8000000000000010</Keywords>
\t\t<TimeCreated SystemTime="2026-12-22T10:00:03.0000000Z" />
\t</System>
\t<EventData>
\t\t<Data Name="PID">   100</Data>
\t\t<Data Name="size">    10</Data>
\t</EventData>
</Event>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<EventID>42</EventID>
\t\t<Task>11</Task>
\t\t<Keywords>0x8000000000000010</Keywords>
\t\t<TimeCreated SystemTime="2026-12-22T10:00:04.0000000Z" />
\t</System>
\t<EventData>
\t\t<Data Name="PID">   200</Data>
\t\t<Data Name="size">     5</Data>
\t</EventData>
</Event>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<EventID>43</EventID>
\t\t<Task>11</Task>
\t\t<Keywords>0x8000000000000020</Keywords>
\t\t<TimeCreated SystemTime="2026-12-22T10:00:05.0000000Z" />
\t</System>
\t<EventData>
\t\t<Data Name="PID">   200</Data>
\t\t<Data Name="size">     7</Data>
\t</EventData>
</Event>
<Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
\t<System>
\t\t<EventID>11</EventID>
\t\t<Task>10</Task>
\t\t<Keywords>0x8000000000000010</Keywords>
\t</System>
\t<EventData>
\t\t<Data Name="PID">   300</Data>
\t</EventData>
</Event>
</Events>
"""


class SessionNameTests(unittest.TestCase):
    def test_make_session_name_is_prefixed_and_unique_per_pid(self):
        now = datetime.datetime(2026, 12, 22, 9, 30, 15)
        self.assertEqual("MemPilotEtwSpike-20261222093015-1234", spike.make_session_name(now, 1234))
        self.assertTrue(spike.is_our_session(spike.make_session_name()))
        self.assertFalse(spike.is_our_session("SomeOtherTrace"))
        self.assertFalse(spike.is_our_session(""))

    def test_parse_active_sessions_only_returns_our_prefix(self):
        text = (
            "Data Collector Set                      Type                          Status\n"
            "-------------------------------------------------------------------------------\n"
            "MemPilotEtwSpike-20261222093015-1234    Trace                         Running\n"
            "MemPilotEtwSpike-20261222093015-1234    Trace                         Running\n"
            "SomeoneElse                            Trace                         Running\n"
        )
        self.assertEqual(["MemPilotEtwSpike-20261222093015-1234"], spike.parse_active_sessions(text))
        self.assertEqual([], spike.parse_active_sessions(""))


class ProbeReportTests(unittest.TestCase):
    def test_probe_ok_requires_admin_tools_provider_and_no_leftovers(self):
        ok = spike.probe_report(True, "C:/Windows/system32/logman.exe", "C:/Windows/system32/tracerpt.exe",
                                "Microsoft-Windows-Kernel-Network  {7DD42A49}", [])
        self.assertTrue(ok["ok"])

    def test_probe_reports_each_blocker(self):
        no_admin = spike.probe_report(False, "logman", "tracerpt", "Microsoft-Windows-Kernel-Network", [])
        self.assertFalse(no_admin["ok"])
        self.assertFalse(next(c for c in no_admin["checks"] if c["name"] == "admin")["ok"])

        no_provider = spike.probe_report(True, "logman", "tracerpt", "Other-Provider", [])
        self.assertFalse(no_provider["ok"])
        self.assertIn("not listed", next(c for c in no_provider["checks"] if c["name"] == "provider")["detail"])

        leftover = spike.probe_report(True, "logman", "tracerpt", "Microsoft-Windows-Kernel-Network",
                                      ["MemPilotEtwSpike-x"])
        self.assertFalse(leftover["ok"])
        self.assertIn("leftover", next(c for c in leftover["checks"] if c["name"] == "leftover-sessions")["detail"])


class ParseAndAggregateTests(unittest.TestCase):
    def test_parse_events_xml_extracts_metadata_and_header_counters(self):
        events = spike.parse_events_xml(SAMPLE_XML)
        self.assertEqual(7, len(events))
        header = events[0]
        self.assertEqual(0, header["eventId"])
        self.assertEqual(3, header["eventsLost"])
        tcp = events[1]
        self.assertEqual((10, 100, 10, 10), (tcp["eventId"], tcp["pid"], tcp["size"], tcp["task"]))
        self.assertEqual("1.1.1.1", tcp["daddr"])
        self.assertEqual(443, tcp["dport"])
        self.assertEqual([], spike.parse_events_xml(""))

    def test_aggregate_counts_only_real_data_events(self):
        agg = spike.aggregate(spike.parse_events_xml(SAMPLE_XML))
        totals = agg["totals"]
        self.assertEqual(4, totals["countedEvents"])     # 10, 11, 42, 43
        self.assertEqual(2, totals["skippedEvents"])     # 18 (copy) + missing size
        self.assertEqual(15, totals["sentBytes"])        # 10 + 5
        self.assertEqual(27, totals["receivedBytes"])    # 20 + 7

        rows = {r["pid"]: r for r in agg["processes"]}
        self.assertEqual({100, 200}, set(rows))
        tcp = rows[100]
        self.assertEqual((10, 20, 2), (tcp["sentBytes"], tcp["receivedBytes"], tcp["events"]))
        self.assertEqual((10, 20), (tcp["tcpSentBytes"], tcp["tcpReceivedBytes"]))
        self.assertEqual(2, tcp["ipv4Events"])
        udp = rows[200]
        self.assertEqual((5, 7), (udp["udpSentBytes"], udp["udpReceivedBytes"]))
        self.assertEqual(1, udp["ipv6Events"])
        self.assertEqual(1, udp["ipv4Events"])

    def test_aggregate_ignores_bad_numbers(self):
        agg = spike.aggregate([
            {"eventId": 10, "pid": None, "size": 5, "keywords": None},
            {"eventId": 10, "pid": 1, "size": None, "keywords": None},
            {"eventId": 10, "pid": 1, "size": 5, "keywords": "not-hex"},
        ])
        self.assertEqual(1, agg["totals"]["countedEvents"])
        self.assertEqual(2, agg["totals"]["skippedEvents"])
        self.assertEqual(0, agg["processes"][0]["ipv4Events"])
        self.assertEqual(0, agg["processes"][0]["ipv6Events"])
        self.assertEqual(5, agg["processes"][0]["sentBytes"])


class GameDetectionTests(unittest.TestCase):
    def test_known_games_and_anticheat_hints(self):
        self.assertTrue(spike.is_game_process("DeltaForceClient-Win64-Shipping.exe"))
        self.assertTrue(spike.is_game_process("EasyAntiCheat.exe"))
        self.assertFalse(spike.is_game_process("vgc.exe"))  # unknown exe stays false
        self.assertFalse(spike.is_game_process("chrome.exe"))
        self.assertFalse(spike.is_game_process(None))


if __name__ == "__main__":
    unittest.main()
