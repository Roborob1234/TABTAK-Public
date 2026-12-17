"""Runs ArmaTAK's own Rust parsers on what TABTAK sends, to prove ArmaTAK accepts it.
   python3 tools/armatak_conformance.py <armatak repo> <dir of .xml files> <work dir>
Copies parse_geochat (src/geochat.rs) and parse_tak_marker (src/tak_markers.rs) out of the ArmaTAK
source unchanged, compiles them with rustc, and prints one line per file:
   <file>  geochat=<sender|room|id|text or None>  marker=<kind|uid|type|callsign|lat|lon|stroke or None>  radio=<cmd|radio|value|seq or None>
Exit code 0 when every file was parsed by the parser it was meant for (chat-* by GeoChat, marker-* by markers)."""
import os, re, subprocess, sys

repo, xml_dir, work = sys.argv[1], sys.argv[2], sys.argv[3]
os.makedirs(work, exist_ok=True)

def block(src, start):
    i = src.index(start)
    # include preceding attributes like #[derive(...)]
    j = src.index("{", i)
    depth = 0
    for k in range(j, len(src)):
        if src[k] == "{": depth += 1
        elif src[k] == "}":
            depth -= 1
            if depth == 0: return src[i:k + 1]
    raise ValueError(start)

g = open(os.path.join(repo, "src", "geochat.rs"), encoding="utf-8").read()
t = open(os.path.join(repo, "src", "tak_markers.rs"), encoding="utf-8").read()
parts = ["#[derive(Debug, PartialEq)]\n" + block(g, "pub struct GeoChatMessage")]
for name in ["fn unescape", "pub(crate) fn attribute", "pub(crate) fn all_attributes", "pub(crate) fn element_text", "pub fn parse_geochat"]:
    parts.append(block(g, name))
# Radio commands (Radios > Harris), when this ArmaTAK has the radio bridge.
rpath = os.path.join(repo, "src", "radio.rs")
has_radio = os.path.exists(rpath)
if has_radio:
    parts.append(block(open(rpath, encoding="utf-8").read(), "pub fn parse_radio_command"))
else:
    parts.append("pub fn parse_radio_command(_x: &str) -> Option<Vec<String>> { None }")
# CAS 9-lines (v0.9.15): ArmaTAK's own parse_nineline, when this ArmaTAK has the BCE bridge.
npath = os.path.join(repo, "src", "ninelines.rs")
has_nineline = os.path.exists(npath)
if has_nineline:
    n = open(npath, encoding="utf-8").read()
    parts.append("#[derive(Debug, Default, PartialEq)]\n" + block(n, "pub struct NineLine"))
    for name in ["fn get(", "pub fn valid_laser_code", "pub fn parse_nineline"]:
        parts.append(block(n, name))
else:
    parts.append("pub struct NineLine;\npub fn parse_nineline(_x: &str) -> Option<NineLine> { None }")
# Emergency alerts (v0.9.32): ArmaTAK's own parse_emergency, when this ArmaTAK relays them.
epath = os.path.join(repo, "src", "emergency.rs")
has_emergency = os.path.exists(epath)
if has_emergency:
    e = open(epath, encoding="utf-8").read()
    # In a module of its own: its helpers (clean, number) share names with others here.
    parts.append("mod limits { pub const MAX_UID: usize = 64; }")
    parts.append("mod emergency {\nuse super::*;\n#[derive(Debug, PartialEq)]\n" + block(e, "pub struct Emergency") + "\n" +
                 "\n".join(block(e, name) for name in ["pub fn is_emergency_type", "fn clean(", "fn number(", "pub fn parse_emergency"]) + "\n}\nuse emergency::parse_emergency;")
else:
    parts.append("pub struct Emergency { pub uid: String, pub cot_type: String, pub callsign: String, pub kind: String, pub cancel: bool }\npub fn parse_emergency(_x: &str) -> Option<Emergency> { None }")
NL_FIELDS = ["type_of_control", "method_of_attack", "ip_name", "ip_uid", "heading", "distance", "description", "mark_type", "laser_code",
             "friendly_uid", "egress_name", "egress_uid", "egress_heading", "egress_distance", "egress_pull", "block_low", "block_high",
             "callsign", "sender", "munition_category", "munition", "has_fah", "fah_offset", "fah_width", "dci", "hae", "remarks"]
t = re.sub(r"(?m)^use crate::.*$", "", t)
t = re.sub(r"(?m)^//!.*$", "", t)
t = t.split("#[cfg(test)]")[0]
main = r'''
fn main() {
    for path in std::env::args().skip(1) {
        let xml = std::fs::read_to_string(&path).unwrap();
        let chat = parse_geochat(&xml).map(|m| format!("{}|{}|{}|{}", m.sender_callsign, m.chatroom, m.chat_id, m.text));
        let marker = parse_tak_marker(&xml).map(|m| format!("{}|{}|{}|{}|{}|{}|{}|{}|{}|{}", m.kind, m.uid, m.cot_type, m.callsign, m.lat, m.lon, m.stroke_color, m.major, m.minor, m.points.split(';').filter(|p| !p.is_empty()).count()));
        let radio = parse_radio_command(&xml).map(|v| v.join("|"));
        NINELINE_PRINT
        if let Some(e) = parse_emergency(&xml) { println!("EMERGENCY\t{}\t{}|{}|{}|{}|{}", std::path::Path::new(&path).file_name().unwrap().to_string_lossy(), e.uid, e.cot_type, e.callsign, e.kind, e.cancel); }
        println!("{}\tgeochat={}\tmarker={}\tradio={}", std::path::Path::new(&path).file_name().unwrap().to_string_lossy(),
            chat.unwrap_or("None".into()), marker.unwrap_or("None".into()), radio.unwrap_or("None".into()));
    }
}
'''
if has_nineline:
    main = main.replace("NINELINE_PRINT", "if let Some(n) = parse_nineline(&xml) { println!(\"NINELINE\\t{}\\t{}\", std::path::Path::new(&path).file_name().unwrap().to_string_lossy(), vec![" +
        ", ".join("n." + f + ".clone()" for f in NL_FIELDS) + "].join(\"\\u{1f}\")); }")
else:
    main = main.replace("NINELINE_PRINT", "let _ = parse_nineline(&xml);")
src = "#![allow(dead_code, unused)]\n" + "\n\n".join(parts) + "\n\n" + t + main
rs = os.path.join(work, "armatak_conformance.rs")
open(rs, "w", encoding="utf-8").write(src)
exe = os.path.join(work, "armatak_conformance")
subprocess.run(["rustc", "--edition", "2021", "-O", "-o", exe, rs], check=True)
files = sorted(os.path.join(xml_dir, f) for f in os.listdir(xml_dir) if f.endswith(".xml"))
out = subprocess.run([exe] + files, capture_output=True, text=True, check=True).stdout
ninelines = {}
emergencies = {}
lines = []
for line in out.splitlines():
    if line.startswith("NINELINE\t"):
        _, fname, values = line.split("\t", 2)
        ninelines[fname] = dict(zip(NL_FIELDS, values.split("\x1f")))
    elif line.startswith("EMERGENCY\t"):
        _, fname, values = line.split("\t", 2)
        emergencies[fname] = values
    else:
        lines.append(line)
print("\n".join(lines))
bad = 0
# 9-lines: ArmaTAK's parse_nineline must read every value the gate expects (<file>.expect), and nothing from other events.
for f in files:
    fname = os.path.basename(f)
    exp = f[:-4] + ".expect"
    if not os.path.exists(exp):
        if fname in ninelines and "nineline" not in fname:
            print("FAIL  armatak      " + fname + " was read as a 9-line but is not one"); bad += 1
        continue
    if not has_nineline:
        print("SKIP  armatak      " + fname + ": this ArmaTAK has no src/ninelines.rs"); continue
    got = ninelines.get(fname)
    want = dict(l.split("=", 1) for l in open(exp, encoding="utf-8").read().splitlines() if "=" in l)
    wrong = [k + "=" + repr(got.get(k) if got else None) + " (want " + repr(v) + ")" for k, v in want.items() if not got or got.get(k) != v]
    ok = got is not None and not wrong
    shown = ", ".join(k + " " + got[k] for k in ["type_of_control", "ip_name", "heading", "distance", "mark_type", "laser_code", "egress_name", "egress_heading", "munition"]) if got else "not read"
    print(("PASS  " if ok else "FAIL  ") + "armatak      " + fname + " read by ArmaTAK's parse_nineline with every line as sent (" + shown + ")" + ("" if ok else ": " + "; ".join(wrong)))
    bad += not ok
for line in lines:
    name, chat, marker, radio = line.split("\t")
    if name.split("-", 1)[-1].startswith("radio-"):
        # Radio commands must reach the radio bridge, and nothing else.
        ok = radio != "radio=None" and chat == "geochat=None" and marker == "marker=None"
        print(("PASS  " if ok else "FAIL  ") + "armatak      " + name + " parsed by ArmaTAK's radio bridge (" + radio[len("radio="):] + ")")
        bad += not ok
        continue
    if name.split("-", 1)[-1].startswith("emergency-") or name.startswith("emergency-"):
        # Emergency alerts must reach ArmaTAK's emergency relay, and not be taken for chat or a marker.
        if not has_emergency:
            print("SKIP  armatak      " + name + ": this ArmaTAK has no src/emergency.rs"); continue
        got = emergencies.get(name)
        ok = got is not None and chat == "geochat=None" and marker == "marker=None"
        print(("PASS  " if ok else "FAIL  ") + "armatak      " + name + " parsed by ArmaTAK's emergency relay (" + (got or "not read") + ")")
        bad += not ok
        continue
    if name in emergencies:
        print("FAIL  armatak      " + name + " was read as an emergency alert but is not one"); bad += 1; continue
    want_chat = "chat" in name
    ok = (chat != "geochat=None" and marker == "marker=None") if want_chat else (marker != "marker=None" and chat == "geochat=None")
    what = " parsed by ArmaTAK's GeoChat parser" if want_chat else " parsed by ArmaTAK's marker parser"
    # Shapes: ArmaTAK must read circles and ellipses as ellipse markers, the rest as polylines.
    if "shape-" in name and "delete" not in name and ok:
        f = marker[len("marker="):].split("|")
        if "circle" in name or "ellipse" in name:
            ok = f[0] == "ellipse" and float(f[7]) > 0 and float(f[8]) > 0
            what += f" as an ellipse marker ({f[7]} x {f[8]} m half-axes)"
        else:
            ok = f[0] == "poly" and int(f[9]) >= 2
            what += f" as a polyline marker ({f[9]} points)"
    print(("PASS  " if ok else "FAIL  ") + "armatak      " + name + what)
    bad += not ok
sys.exit(bad)
