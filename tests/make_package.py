import zipfile, io, sys, os
out = sys.argv[1]
manifest = '''<MissionPackageManifest version="2"><Configuration><Parameter name="uid" value="pkg-test-1"/><Parameter name="name" value="OBJ Iron package"/></Configuration>
<Contents><Content ignore="false" zipEntry="a1/marker.cot"/><Content ignore="false" zipEntry="a2/route.cot"/><Content ignore="false" zipEntry="overlay.kmz"/></Contents></MissionPackageManifest>'''
marker = '''<?xml version="1.0" encoding="UTF-8" standalone="yes"?><event version="2.0" uid="m-checkpoint-1" type="a-h-G" time="2026-03-20T16:00:00Z" start="2026-03-20T16:00:00Z" stale="2026-03-21T16:00:00Z" how="h-g-i-g-o"><point lat="39.86" lon="25.22" hae="0" ce="9999999" le="9999999"/><detail><contact callsign="CP Enemy"/><usericon iconsetpath="COT_MAPPING_2525B/a-h/a-h-G"/></detail></event>'''
route = '''<event version="2.0" uid="route-1" type="b-m-r" time="2026-03-20T16:00:00Z" start="2026-03-20T16:00:00Z" stale="2026-03-21T16:00:00Z" how="h-e"><point lat="39.85" lon="25.2" hae="0"/><detail><link uid="r1p1" callsign="SP" type="b-m-p-w" point="39.85,25.20" relation="c"/><link uid="r1p2" callsign="CP1" type="b-m-p-c" point="39.855,25.21" relation="c"/><link uid="r1p3" callsign="RP" type="b-m-p-w" point="39.86,25.215" relation="c"/><contact callsign="Route Blue"/><strokeColor value="-16776961"/></detail></event>'''
kml = '''<?xml version="1.0" encoding="UTF-8"?><kml xmlns="http://www.opengis.net/kml/2.2"><Document>
<Style id="red"><LineStyle><color>ff0000ff</color></LineStyle><PolyStyle><color>400000ff</color></PolyStyle></Style>
<StyleMap id="redmap"><Pair><key>normal</key><styleUrl>#red</styleUrl></Pair><Pair><key>highlight</key><styleUrl>#red</styleUrl></Pair></StyleMap>
<Folder><name>Objs</name>
<Placemark><name>OBJ Iron</name><styleUrl>#redmap</styleUrl><Polygon><outerBoundaryIs><LinearRing><coordinates>25.21,39.86,0 25.23,39.86,0 25.23,39.87,0 25.21,39.87,0</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>
<Placemark><name>Phase line</name><LineString><coordinates>25.19,39.84 25.24,39.845</coordinates></LineString></Placemark>
<Placemark><name>HLZ Crow</name><description><![CDATA[<b>Landing</b> zone]]></description><Point><coordinates>25.205,39.848,0</coordinates></Point></Placemark>
</Folder></Document></kml>'''
kmz = io.BytesIO()
with zipfile.ZipFile(kmz, 'w') as z: z.writestr('doc.kml', kml)
ms = open(os.path.join(os.path.dirname(out), 'Local_Test_ms.xml'), 'w')
with zipfile.ZipFile(out, 'w') as z:
    z.writestr('MANIFEST/manifest.xml', manifest)
    z.writestr('a1/marker.cot', marker)
    z.writestr('a2/route.cot', route)
    z.writestr('overlay.kmz', kmz.getvalue())
    z.writestr('maps/Salkhad_Topo.xml', '<customMapSource><name>Pkg Topo</name><minZoom>1</minZoom><maxZoom>5</maxZoom><tileType>png</tileType><url>https://example.invalid/{$z}/{$x}/{$y}.png</url></customMapSource>')
    z.writestr('photo.jpg', b'\xff\xd8\xff')
