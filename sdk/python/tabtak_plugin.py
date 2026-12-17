"""TABTAK Plugin SDK 1.0 for Python 3.8+ (plugin API 1). MIT licence: see LICENSE.

A plugin is a separate program that TABTAK starts. Copy this file next to your main.py, then:

    import tabtak_plugin as tak
    p = tak.connect()
    p.add_tile("hello", "Hello")
    @p.on("tile")
    def tile(msg): p.open_page("main")
    p.set_page("main", "Hello", tak.Page().heading("Hi").button("go", "Press me", accent=True))
    p.run()

Everything the plugin shows is drawn by TABTAK, inside its window and the Rabbit Field Tablet.
No third-party packages are needed.
"""
import json
import os
import socket
import threading
import uuid
import math

API_VERSION = 1

POSITION, CONTACTS, CHAT_READ, CHAT_SEND, COT_SEND, MAP = "position", "contacts", "chat.read", "chat.send", "cot.send", "map"


class Page:
    """A side-panel page. Chain the methods, then pass it to Plugin.set_page."""

    def __init__(self):
        self.items = []

    def _add(self, **d):
        self.items.append({k: v for k, v in d.items() if v is not None})
        return self

    def heading(self, text):
        return self._add(type="heading", text=text)

    def text(self, text, color=None, size=13):
        """color: "#rrggbb" or "#aarrggbb"."""
        return self._add(type="text", text=text, color=color, size=size)

    def button(self, id, text, accent=False, half=False):
        """A tap sends a "click" event (page, id). Two half buttons in a row sit side by side."""
        return self._add(type="button", id=id, text=text, accent=accent, half=half)

    def check(self, id, text, value):
        return self._add(type="check", id=id, text=text, value=bool(value))

    def field(self, id, value="", label=None, numeric=False, password=False):
        """A text box: "field" events carry value, and enter=True when Enter is pressed."""
        return self._add(type="field", id=id, value=value, label=label, numeric=numeric, password=password)

    def keys(self, columns, keys):
        """keys: list of (id, text) or (id, text, sub, lit)."""
        out = []
        for k in keys:
            k = list(k) + [None, False][len(k) - 2:]
            out.append({"id": k[0], "text": k[1], "sub": k[2], "on": bool(k[3])})
        return self._add(type="keys", columns=columns, keys=out)

    def table(self, id, columns, rows, weights=None, empty=None):
        """rows: list of (row_id or None, [cells], "#rrggbb" or None). A tap sends a "row" event."""
        return self._add(type="table", id=id, columns=list(columns), weights=weights or [1] * len(columns), empty=empty,
                         rows=[{"id": r[0], "cells": [str(c) for c in r[1]], "color": r[2] if len(r) > 2 else None} for r in rows])

    def display(self, lines, transmitting=False):
        """A dark radio-style display with monospaced lines."""
        return self._add(type="display", lines=list(lines), tx=transmitting)


def point(id, lat, lon, label=None, sidc=None, icon=None, glyph=None, color=None, size=None):
    """A point: a 2525C symbol (sidc), a PNG from your folder (icon), a TABTAK line icon (glyph) or a dot."""
    return _item(id=id, kind="point", lat=lat, lon=lon, label=label, sidc=sidc, icon=icon, glyph=glyph, color=color, size=size)


def text(id, lat, lon, text, color="#ffffff", size=None):
    return _item(id=id, kind="text", lat=lat, lon=lon, label=text, color=color, size=size)


def circle(id, lat, lon, radius_m, color="#ffffff", fill=None, width=None, dashed=None, label=None):
    return _item(id=id, kind="circle", lat=lat, lon=lon, radius=radius_m, color=color, fill=fill, width=width, dashed=dashed, label=label)


def line(id, points, color="#ffffff", width=None, dashed=None, label=None):
    return _item(id=id, kind="line", points=[[a, b] for a, b in points], color=color, width=width, dashed=dashed, label=label)


def area(id, points, color="#ffffff", fill=None, width=None, dashed=None, label=None):
    return _item(id=id, kind="area", points=[[a, b] for a, b in points], color=color, fill=fill, width=width, dashed=dashed, label=label)


def _item(**d):
    return {k: v for k, v in d.items() if v is not None}


def offset(lat, lon, bearing_deg, metres):
    """The point a distance along a bearing (degrees true) from lat/lon (great circle)."""
    r = 6371008.8
    d, b, f1, l1 = metres / r, math.radians(bearing_deg), math.radians(lat), math.radians(lon)
    f2 = math.asin(math.sin(f1) * math.cos(d) + math.cos(f1) * math.sin(d) * math.cos(b))
    l2 = l1 + math.atan2(math.sin(b) * math.sin(d) * math.cos(f1), math.cos(d) - math.sin(f1) * math.sin(f2))
    return math.degrees(f2), (math.degrees(l2) + 540) % 360 - 180


def distance(lat1, lon1, lat2, lon2):
    f1, f2 = math.radians(lat1), math.radians(lat2)
    a = math.sin((f2 - f1) / 2) ** 2 + math.cos(f1) * math.cos(f2) * math.sin(math.radians(lon2 - lon1) / 2) ** 2
    return 2 * 6371008.8 * math.atan2(math.sqrt(a), math.sqrt(1 - a))


class Plugin:
    """The connection to TABTAK. Register handlers with @plugin.on("event"), then call run()."""

    def __init__(self, sock):
        self._sock = sock
        self._file = sock.makefile("r", encoding="utf-8", newline="\n")
        self._lock = threading.Lock()
        self._handlers = {}
        self.permissions, self.data_dir, self.tabtak_version, self.callsign = [], "", "", ""
        self.self_pos = None        # last "self" event (needs "position")
        self.view = None            # last "view" event: lat, lon, zoom
        self.contacts = {}          # uid -> last "contact" event (after subscribe_contacts)

    # ---------- sending ----------

    def send(self, msg):
        """Sends a raw protocol message (see PROTOCOL.md). Safe from any thread."""
        data = (json.dumps({k: v for k, v in msg.items() if v is not None}, separators=(",", ":")) + "\n").encode("utf-8")
        with self._lock:
            self._sock.sendall(data)

    def add_tile(self, id, name, glyph="puzzle", icon=None):
        """A tile in TABTAK's menu (at most 4). A tap sends a "tile" event with this id."""
        self.send({"type": "tile.add", "id": id, "name": name, "glyph": glyph, "icon": icon})

    def remove_tile(self, id):
        self.send({"type": "tile.remove", "id": id})

    def set_page(self, page, title, content):
        self.send({"type": "page.set", "page": page, "title": title, "items": content.items})

    def open_page(self, page):
        self.send({"type": "page.open", "page": page})

    def close_page(self):
        self.send({"type": "page.close"})

    def set_layer(self, layer, name, items, visible=True):
        """Replaces everything on a map layer. items: from point(), circle(), line(), area(), text()."""
        self.send({"type": "layer.set", "layer": layer, "name": name, "visible": visible, "items": list(items)})

    def update_layer(self, layer, items=(), remove=()):
        self.send({"type": "layer.update", "layer": layer, "items": list(items), "remove": list(remove)})

    def remove_layer(self, layer):
        self.send({"type": "layer.remove", "layer": layer})

    def add_context_entry(self, id, label, target="contact", types=None):
        """Right-click / long-press entry. target: contact, map (an empty spot) or any. types: e.g. "a-h"."""
        self.send({"type": "context.add", "id": id, "label": label, "target": target, "types": types})

    def add_details_button(self, id, label, types=None):
        self.send({"type": "details.add", "id": id, "label": label, "types": types})

    def banner(self, text, seconds=6):
        self.send({"type": "banner", "text": text, "seconds": seconds})

    def log(self, text):
        self.send({"type": "log", "text": text})

    def subscribe_contacts(self, *types):
        """Needs "contacts". types: CoT type prefixes such as "a-h"; none = everything."""
        self.send({"type": "subscribe", "contacts": True, "types": list(types)})

    def goto(self, lat, lon, zoom=None):
        """Needs "map"."""
        self.send({"type": "map.goto", "lat": lat, "lon": lon, "zoom": zoom})

    def send_chat(self, text, to="All Chat Rooms"):
        """Needs "chat.send". Sent as the player."""
        self.send({"type": "chat.send", "to": to, "text": text})

    def send_marker(self, lat, lon, callsign, type="b-m-p-s-m", remarks=None, color=None, uid=None):
        """Needs "cot.send". Shares a marker with everyone and shows it here. Returns its uid."""
        uid = uid or "%s.%s" % (os.environ.get("TABTAK_PLUGIN_ID", "plugin"), uuid.uuid4().hex[:12])
        self.send({"type": "cot.send", "marker": {"uid": uid, "type": type, "lat": lat, "lon": lon,
                                                  "callsign": callsign, "remarks": remarks, "color": color}})
        return uid

    def send_cot(self, xml):
        """Needs "cot.send". One CoT <event>, sent as it is."""
        self.send({"type": "cot.send", "xml": xml})

    def delete_sent(self, uid):
        self.send({"type": "cot.delete", "uid": uid})

    # ---------- receiving ----------

    def on(self, event_type):
        """Decorator: @plugin.on("click") def f(msg): ... Event types are listed in PROTOCOL.md."""
        def deco(fn):
            self._handlers.setdefault(event_type, []).append(fn)
            return fn
        return deco

    def _read(self):
        while True:
            line = self._file.readline()
            if not line:
                return None
            line = line.strip()
            if line:
                try:
                    return json.loads(line)
                except ValueError:
                    continue

    def run(self):
        """Handles TABTAK's events until TABTAK closes or turns the plugin off."""
        while True:
            try:
                msg = self._read()
            except OSError:
                return
            if msg is None or msg.get("type") == "shutdown":
                return
            t = msg.get("type")
            if t == "self":
                self.self_pos = msg
            elif t == "view":
                self.view = msg
            elif t == "contact":
                self.contacts[msg["uid"]] = msg
            elif t == "contact.removed":
                self.contacts.pop(msg.get("uid"), None)
            for fn in self._handlers.get(t, []) + self._handlers.get("*", []):
                try:
                    fn(msg)
                except Exception as e:  # a handler error must not stop the plugin
                    try:
                        self.log("handler error: %r" % e)
                    except OSError:
                        return


def connect():
    """Connects to the TABTAK that started this program. Raises if TABTAK did not start it."""
    port, key = os.environ.get("TABTAK_PLUGIN_PORT"), os.environ.get("TABTAK_PLUGIN_KEY")
    if not port or not key:
        raise RuntimeError("Not started by TABTAK: put this plugin in TABTAK's Plugins folder and turn it on under Settings > Plugins.")
    s = socket.create_connection(("127.0.0.1", int(port)))
    s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    p = Plugin(s)
    p.send({"type": "hello", "key": key, "api": API_VERSION})
    while True:
        m = p._read()
        if m is None:
            raise RuntimeError("TABTAK closed the connection (was the plugin turned off?)")
        if m.get("type") == "welcome":
            p.permissions = m.get("permissions", [])
            p.data_dir = m.get("data_dir", "")
            p.tabtak_version = m.get("tabtak", "")
            p.callsign = m.get("callsign", "")
            return p
        if m.get("type") == "error":
            raise RuntimeError("TABTAK refused the plugin: %s" % m.get("text"))
