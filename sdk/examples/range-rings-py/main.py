"""Range rings: the TABTAK Plugin SDK example, in Python (MIT licence).

Shows every kind of thing a plugin can add: a menu tile, a page with text boxes, buttons and a tick box,
a map layer, right-click entries, a details-page button, a banner, and (with permission) a shared marker.
"""
import tabtak_plugin as tak

p = tak.connect()
state = {"spacing": 500.0, "count": 3, "labels": True, "centre": None, "name": ""}


def draw():
    c = state["centre"]
    if c is None:
        p.set_layer("rings", "Range rings", [])
        return
    lat, lon = c
    items = [tak.point("centre", lat, lon, glyph="locate", color="#ffd040", size=20)]
    for i in range(1, state["count"] + 1):
        r = state["spacing"] * i
        items.append(tak.circle("ring%d" % i, lat, lon, r, color="#ffd040", width=1.5, dashed=(i % 2 == 0)))
        if state["labels"]:
            la, lo = tak.offset(lat, lon, 0, r)
            items.append(tak.text("label%d" % i, la, lo, "%g m" % r if r < 1000 else "%g km" % (r / 1000), color="#ffd040", size=18))
    p.set_layer("rings", "Range rings", items)


def page():
    c = state["centre"]
    pg = (tak.Page()
          .text("Rings every set distance around a centre. Right-click (or long-press) the map or a contact to put rings there.")
          .field("spacing", "%g" % state["spacing"], label="Ring spacing (m)", numeric=True)
          .field("count", "%d" % state["count"], label="Number of rings (1-10)", numeric=True)
          .check("labels", "Show distances", state["labels"])
          .button("onme", "Rings on me", accent=True))
    if c is not None:
        pg.text("Centre: %s %.5f, %.5f" % (state["name"], c[0], c[1]), color="#ffd040")
        pg.button("clear", "Clear rings", half=True)
        if tak.COT_SEND in p.permissions:
            pg.button("share", "Share centre as marker", half=True)
    p.set_page("main", "Range rings", pg)


def centre(lat, lon, name):
    state["centre"], state["name"] = (lat, lon), name
    draw()
    page()


p.add_tile("rings", "Range rings", glyph="rangebearing")
p.add_context_entry("here", "Range rings here", target="map")
p.add_context_entry("on", "Range rings on this", target="contact")
p.add_details_button("on", "Range rings on this", types="a-h")
page()
draw()


@p.on("tile")
def _(m):
    p.open_page("main")


@p.on("click")
def _(m):
    if m["id"] == "onme":
        s = p.self_pos
        if s is None:
            p.banner("No own position yet: join Arma with ArmaTAK, or right-click the map.")
            return
        centre(s["lat"], s["lon"], "me")
    elif m["id"] == "clear":
        state["centre"] = None
        draw()
        page()
    elif m["id"] == "share" and state["centre"]:
        lat, lon = state["centre"]
        p.send_marker(lat, lon, "Rings centre", remarks="Range rings: %d x %g m" % (state["count"], state["spacing"]))
        p.banner("Shared the rings' centre as a marker.")


@p.on("field")
def _(m):
    try:
        v = float(m["value"])
    except ValueError:
        return
    if m["id"] == "spacing" and 1 <= v <= 100000:
        state["spacing"] = v
    elif m["id"] == "count" and 1 <= v <= 10:
        state["count"] = int(v)
    draw()
    if m.get("enter"):
        page()


@p.on("check")
def _(m):
    state["labels"] = m["value"]
    draw()


@p.on("context")
def _(m):
    centre(m["lat"], m["lon"], m.get("callsign") or "spot")
    p.open_page("main")


@p.on("details")
def _(m):
    centre(m["lat"], m["lon"], m.get("callsign", ""))
    p.open_page("main")


p.run()
