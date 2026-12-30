"""Offline routing and receipt regression tests. Never starts AutoCAD or T30."""
from pathlib import Path
import io
import json
import runpy
import sys
import unittest
from unittest.mock import patch

here = Path(__file__).resolve().parent
target = here.parent / "tools" / "live" / "native_route.py"
if not target.exists():
    target = here / "native_route.py"
module = runpy.run_path(str(target))
plan = module["plan"]
check = module["verify"]
pin = "a" * 64


def host(pid=1, disc="architecture"):
    return dict(mode=disc, pid=pid, hwnd=pid*15, visible=True, linked=False,
                ready=True, ok=True, route="COM", available_draw_tool="t30_draw_"+disc)


def request():
    return dict(spec=dict(
        walls=[dict(start=[0, 0], end=[9600, 0], height=3600, thickness=250)],
        openings=[dict(wall=0, offset=7500, height=2100, width=1400, kind="door",
                       leaves=[900, 500], side="right")]),
        hosts=[host()], targets={"architecture": 1})


def receipt():
    a = dict(type="TDbWall", handle="1AE", index=0, source_index=0, start=[0, 0], end=[4800, 0],
             thickness=250, height=3600, measured_area_m2=0)
    b = dict(a, index=1, handle="1AF", start=[4800, 0], end=[9600, 0], measured_area_m2=2.94)
    door = dict(type="TDbGroupOpening", handle="2A", index=0, wall=1, source_wall=0, kind="门",
                point=[7500, 0], width=1400, height=2100, sill=0,
                leaves=[900, 500], side="right", hinge="both")
    return dict(ok=True, mode="architecture", pid=1, hwnd=15, file="native.dwg", reopened="native.dwg",
                native=dict(TDbWall=2, TDbGroupOpening=1), objects=[a, b, door])


class NativeRoute(unittest.TestCase):
    def test_pending_never_verified(self):
        p = plan(request())
        self.assertFalse(p["nativeVerified"])
        self.assertTrue(p["copyOnly"] and p["planOnly"])
        self.assertFalse(p["blocked"])
        for row in p["items"]:
            self.assertEqual((row["state"], row["pid"], row["hwnd"], row["mode"]),
                             ("native_pending", 1, 15, "strict"))

    def test_no_target_no_guess(self):
        for change in [dict(targets={}), dict(targets=dict(architecture=2)), dict(hosts=[host(), host()]),
                       dict(hosts=[host(2)]), dict(hosts=[host(1, "structure")]),
                       dict(hosts=[dict(host(), ready=False)]), dict(hosts=[dict(host(), blocked="对话框")]),
                       dict(hosts=[dict(host(), available_draw_tool="fake")]),
                       dict(hosts=[dict(host(), started=True)]), dict(hosts=[dict(host(), timeout=True)]),
                       dict(hosts=[host(1), host(2)]), dict(failed=dict(architecture="reopen_failed"))]:
            with self.subTest(change=change):
                p = plan(dict(request(), **change))
                self.assertTrue(p["blocked"])
                self.assertTrue(all("pid" not in i and "alternative" not in i for i in p["items"]))

    def test_linked_multiple(self):
        p = plan(dict(request(), hosts=[dict(host(), linked=True, route="T30LINK"), host(2)]))
        self.assertFalse(p["blocked"])

    def test_optional_and_strict(self):
        items = [dict(kind=k, count=1) for k in module["PARTS"]]
        prefer = plan(dict(items=items, hosts=[]))
        self.assertFalse(prefer["blocked"])
        self.assertTrue(prefer["separateDisciplines"])
        self.assertTrue(all(i.get("alternative") and i["reason"] and i["preferred"] for i in prefer["items"]))
        strict = plan(dict(items=items, hosts=[], mode="strict"))
        self.assertTrue(strict["blocked"])
        self.assertTrue(all(i["state"] == "hold" and "alternative" not in i for i in strict["items"]))
        self.assertTrue(plan(dict(items=items))["blocked"])

    def test_host_steps_are_not_automatic_linework(self):
        for kind in ("grids", "dimensions", "symbols", "notes", "stairs", "roof",
                     "section", "elevation", "fixtures", "furniture", "titleblock"):
            x = dict(items=[dict(kind=kind, count=1)], hosts=[host()], targets={"architecture": 1})
            item = plan(x)["items"][0]
            self.assertEqual(item["state"], "native_host_step")
            self.assertTrue(item["action"] and item["verifyAfterReopen"])
            self.assertNotIn("alternative", item)
            self.assertTrue(plan(dict(x, hosts=[dict(host(), blocked="busy")]))["blocked"])
            self.assertTrue(plan(dict(items=x["items"]))["blocked"])

    def test_column_prototype_in_pinned_architecture(self):
        r = dict(items=[dict(kind=k, count=1) for k in ("walls","columns","dimensions","notes")],
                 hosts=[host()], targets={"architecture": 1}, mode="strict")
        p = plan(r)
        self.assertFalse(p["blocked"] or p["separateDisciplines"])
        column = p["items"][1]
        self.assertEqual((column["pid"], column["hwnd"], column["state"]), (1, 15, "native_host_step"))
        self.assertIn("TDbColumn", column["action"])
        for item in p["items"][2:]:
            self.assertEqual(item["adapter"], "native_finish.py")
        for override in [dict(hosts=[dict(host(), blocked="modal")]), dict(targets={"architecture":2}),
                         dict(failed={"structure":"timeout"}), dict(targets={})]:
            self.assertTrue(plan(dict(r, **override))["blocked"])

    def test_failed_preview_does_not_skip_host_inspection(self):
        r = dict(request(), hosts=[dict(host(), ready=False)], failed={"architecture":"unsupported"})
        self.assertTrue(plan(r)["blocked"])

    def test_invalid(self):
        for data in [dict(request(), mode="typo"), dict(request(), path="master.dwg"),
                     dict(request(), targets=dict(architecture=True)), dict(items=[]),
                     dict(items=[dict(kind="walls", count=True)]),
                     dict(items=[dict(kind="openings", count=1)]),
                     dict(items=[dict(kind="out", count=1)]), dict(items=[], spec={})]:
            with self.assertRaises(ValueError):
                plan(data)

    def test_split_wall_group_door(self):
        good = check(request(), receipt(), pin, pin)
        self.assertTrue(good["nativeVerified"])
        self.assertEqual(good["native"]["TDbWall"], 2)
        self.assertEqual(good["scope"]["walls"], 1)

    def test_stale_report(self):
        for change in [dict(ok=False), dict(reopened="other"), dict(native={}), dict(pid=2),
                       dict(objects=[]), dict(mode="structure"), dict(hwnd=23)]:
            with self.assertRaises(ValueError):
                check(request(), dict(receipt(), **change), pin, pin)
        with self.assertRaises(ValueError):
            check(request(), receipt(), pin, "b"*64)

    def test_wall_and_opening_conflicts(self):
        for index, change in [(1, dict(measured_area_m2=0)), (0, dict(end=[4802, 0])),
                              (1, dict(source_index=-1)), (0, dict(thickness=200)),
                              (2, dict(type="AcDbBlockReference")), (2, dict(side="left")),
                              (2, dict(wall=0)), (2, dict(handle="1af")),
                              (2, dict(leaves=[500, 900])), (2, dict(point=[7600, 0]))]:
            with self.subTest(change=change), self.assertRaises(ValueError):
                r = receipt()
                r["objects"][index].update(change)
                check(request(), r, pin, pin)

    def test_strict_column_beam(self):
        q = dict(mode="strict", spec=dict(columns=[dict(x=10, y=20, b=550, h=650)],
                                          beams=[dict(start=[10, 20], end=[10, 2020], b=200, h=500)]))
        r = dict(mode="structure", file="x", reopened="x", ok=True,
                 native={"TDbColumn": 1, "TDbStruBeam": 1},
                 objects=[dict(type="TDbColumn", handle="123", b=550, h=650, center=[10, 20], index=0),
                          dict(type="TDbStruBeam", handle="124", b=200, h=500,
                               bbox=[[-90, 20, -500], [110, 2020, 0]], index=0)])
        self.assertTrue(check(q, r, pin, pin)["nativeVerified"])
        r["objects"][0]["center"][0] = 20
        with self.assertRaises(ValueError):
            check(q, r, pin, pin)

    def test_cli(self):
        with patch.object(sys, "argv", ["native_route.py", "-"]), patch.object(sys, "stdin") as stdin, \
             patch.object(sys, "stdout", new_callable=io.StringIO) as out:
            stdin.buffer = io.BytesIO(json.dumps(request()).encode())
            self.assertEqual(module["main"](), 0)
            self.assertTrue(json.loads(out.getvalue())["planOnly"])
            stdin.buffer = io.BytesIO(b'{"mode":"prefer","mode":"strict"}')
            with self.assertRaises(ValueError):
                module["main"]()


if __name__ == "__main__":
    unittest.main()
