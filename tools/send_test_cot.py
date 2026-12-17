#!/usr/bin/env python3
"""Sends ArmaTAK-shaped CoT to the map so you can test it without Arma.

    python send_test_cot.py [--host 127.0.0.1] [--self-port 4349] [--team-port 4242] [--seconds 60]

Plays a squad walking east, a vehicle driving, a helicopter orbiting, a hostile
marker, an ellipse and a rectangle, all near 39.85 N 25.20 E.
"""
import argparse, math, socket, time
from datetime import datetime, timedelta, timezone

def ts(t): return t.strftime("%Y-%m-%dT%H:%M:%S.%fZ")[:-4] + "Z"

def unit(uid, typ, lat, lon, callsign, course, speed, group="Cyan", stale=360):
    now = datetime.now(timezone.utc)
    return (f'<?xml version="1.0" encoding="UTF-8"?><event version="2.0" uid="{uid}" type="{typ}" how="m-g" '
            f'time="{ts(now)}" start="{ts(now)}" stale="{ts(now + timedelta(seconds=stale))}">'
            f'<point lat="{lat:.7f}" lon="{lon:.7f}" hae="120.0" ce="9999999" le="9999999"/>'
            f'<detail><contact callsign="{callsign}"/><__group name="{group}" role="Team Member"/>'
            f'<track course="{course:.0f}" speed="{speed:.1f}"/>'
            f'<takv device="Samsung S24" os="Arma 3" platform="ARMATAK" version="0.9.0.0"/>'
            f'<remarks>ARMATAK | test sender</remarks></detail></event>')

def marker(uid, typ, lat, lon, callsign):
    now = datetime.now(timezone.utc)
    return (f'<event version="2.0" uid="{uid}" type="{typ}" how="h-g-i-g-o" time="{ts(now)}" start="{ts(now)}" '
            f'stale="{ts(now + timedelta(minutes=10))}"><point lat="{lat}" lon="{lon}" hae="0" ce="9999999" le="9999999"/>'
            f'<detail><contact callsign="{callsign}"/><remarks>{callsign}</remarks></detail></event>')

def ellipse(uid, lat, lon, major, minor, angle, callsign):
    now = datetime.now(timezone.utc)
    return (f'<event version="2.0" uid="{uid}" type="u-d-c-e" how="h-e" time="{ts(now)}" start="{ts(now)}" '
            f'stale="{ts(now + timedelta(minutes=10))}"><point lat="{lat}" lon="{lon}" hae="0" ce="9999999" le="9999999"/>'
            f'<detail><shape><ellipse major="{major}" minor="{minor}" angle="{angle}"/></shape>'
            f'<contact callsign="{callsign}"/><strokeColor value="-65536"/><fillColor value="1308557312"/></detail></event>')

def rect(uid, pts, callsign):
    now = datetime.now(timezone.utc)
    links = "".join(f'<link point="{a},{b}"/>' for a, b in pts)
    return (f'<event version="2.0" uid="{uid}" type="u-d-r" how="h-e" time="{ts(now)}" start="{ts(now)}" '
            f'stale="{ts(now + timedelta(minutes=10))}"><point lat="{pts[0][0]}" lon="{pts[0][1]}" hae="0"/>'
            f'<detail>{links}<contact callsign="{callsign}"/><strokeColor value="-16711936"/></detail></event>')

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--self-port", type=int, default=4349)
    ap.add_argument("--team-port", type=int, default=4242)
    ap.add_argument("--seconds", type=float, default=60)
    a = ap.parse_args()
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    send = lambda port, x: s.sendto(x.encode(), (a.host, port))
    lat0, lon0 = 39.85, 25.20
    t0 = time.time()
    while time.time() - t0 < a.seconds:
        t = time.time() - t0
        send(a.self_port, unit("ARMATAK-ME", "a-f-G-U-C-I", lat0, lon0 + t * 1.5e-5, "Rob", 90, 1.4))
        for i, name in enumerate(["Alpha 1-2", "Alpha 1-3", "Alpha 1-4"]):
            send(a.team_port, unit(f"ARMATAK-A1{i+2}", "a-f-G-U-C-I", lat0 + 0.0006 * (i + 1), lon0 - 0.0004 * i + t * 1.5e-5, name, 90, 1.4))
        send(a.team_port, unit("ARMATAK-V1", "a-f-G-E-V-A-A", lat0 - 0.006, lon0 + 0.004 + t * 1e-4, "Bravo 1 (AMV-7)", 90, 8))
        ang = t / 20
        send(a.team_port, unit("ARMATAK-H1", "a-f-A-M-H", lat0 + 0.012 * math.cos(ang), lon0 + 0.016 * math.sin(ang), "Hawk 1 (MH-9)", (math.degrees(ang) + 90) % 360, 40))
        send(a.team_port, unit("ARMATAK-UAV", "a-f-A-M-F-Q", lat0 + 0.02, lon0 + 0.02, "Darter 1", 270, 20))
        send(a.team_port, marker("marker-enemy", "a-h-G", lat0 + 0.004, lon0 + 0.012, "Enemy MG"))
        send(a.team_port, marker("marker-rv", "b-m-p-s-m", lat0 - 0.003, lon0 + 0.009, "RV Gold"))
        send(a.team_port, ellipse("marker-obj", lat0 + 0.004, lon0 + 0.013, 350, 200, 60, "OBJ Iron"))
        send(a.team_port, rect("marker-ao", [(lat0 + 0.010, lon0 - 0.006), (lat0 + 0.010, lon0 + 0.022), (lat0 - 0.010, lon0 + 0.022), (lat0 - 0.010, lon0 - 0.006)], "AO North"))
        time.sleep(1)

if __name__ == "__main__":
    main()
