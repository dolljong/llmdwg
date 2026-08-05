"""Structural check of the geometry CadGenerator writes into AutoCAD.

Run by tools/smoke.ps1 against a DXF exported from the drawing it just made.

Counting entities proves almost nothing. The two mappings easiest to get wrong
both render as garbage while the count stays perfect:

  * SOLID stores its corners in Z order, not around the outline. Feed it the
    outline directly and you get a bowtie.
  * Aligned text is positioned from the second alignment point; leave that unset
    and every centred label collapses onto the insertion point.

So this reads the group codes back and checks the actual numbers. It expects the
drawing produced from tests/LlmDwg.Core.Tests/Fixtures/AllEntities.txt — change
that fixture and the expectations here have to move with it.

    python tools/verify-dxf.py <path to .dxf>
"""
import sys
from collections import defaultdict


def load_entities(path):
    """Return the ENTITIES section as [{type, codes: {code: [values]}}]."""
    with open(path, "r", encoding="utf-8", errors="replace") as fh:
        lines = [ln.rstrip("\r\n") for ln in fh]

    pairs = [(int(lines[i].strip()), lines[i + 1]) for i in range(0, len(lines) - 1, 2)]

    start = next(i for i, (c, v) in enumerate(pairs) if c == 2 and v == "ENTITIES")
    end = next(i for i in range(start, len(pairs))
               if pairs[i][0] == 0 and pairs[i][1] == "ENDSEC")

    entities, current = [], None
    for code, value in pairs[start + 1:end]:
        if code == 0:
            # `seq` keeps the pairs in file order. XDATA needs it: a dimension
            # override list interleaves group codes with values, and an integer
            # variable uses code 1070 for both — so the by-code index below
            # cannot tell them apart, but the sequence can.
            current = {"type": value, "codes": defaultdict(list), "seq": []}
            entities.append(current)
        elif current is not None:
            current["codes"][code].append(value)
            current["seq"].append((code, value))
    return entities, pairs


failures = []


def num(entity, code, index=0, default=None):
    """A group code absent from a DXF entity carries its default value, so a
    missing 72 on a TEXT *means* left-aligned rather than 'no data'."""
    values = entity["codes"][code]
    if index >= len(values):
        if default is None:
            raise KeyError(f"group {code} absent and no default supplied")
        return float(default)
    return float(values[index])


def check(label, actual, expected, tol=1e-6):
    ok = abs(actual - expected) <= tol
    print(f"  {'OK  ' if ok else 'FAIL'} {label}: {actual} (기대 {expected})")
    if not ok:
        failures.append(label)


def main(path):
    entities, pairs = load_entities(path)

    counts = defaultdict(int)
    for e in entities:
        counts[e["type"]] += 1
    print("DXF 엔티티:", dict(sorted(counts.items())))
    # Paper space from the seed template contributes INSERT/ATTRIB/VIEWPORT/MTEXT;
    # only the types below come from the script.

    # ── SOLID: Z order, not outline order ──────────────────────────────────
    solids = [e for e in entities if e["type"] == "SOLID"]
    quad = next(e for e in solids
                if num(e, 12) != num(e, 13) or num(e, 22) != num(e, 23))
    print("\nSOLID 사각형 — 스크립트 외곽순서 (0,1200) (400,1200) (400,1500) (0,1500)")
    check("corner0.x", num(quad, 10), 0)
    check("corner0.y", num(quad, 20), 1200)
    check("corner1.x", num(quad, 11), 400)
    check("corner1.y", num(quad, 21), 1200)
    # The swap: slot 2 takes the *fourth* outline point, slot 3 the third.
    check("corner2.x (Z순서 = 네번째 점)", num(quad, 12), 0)
    check("corner2.y", num(quad, 22), 1500)
    check("corner3.x (Z순서 = 세번째 점)", num(quad, 13), 400)
    check("corner3.y", num(quad, 23), 1500)

    tri = next(e for e in solids if e is not quad)
    print("\nSOLID 삼각형 — 마지막 두 슬롯이 같아야 함")
    check("corner2.x == corner3.x", num(tri, 12), num(tri, 13))
    check("corner2.y == corner3.y", num(tri, 22), num(tri, 23))

    # ── ARC: degrees in the script, radians in the API, degrees back in DXF ─
    arc = next(e for e in entities if e["type"] == "ARC")
    print("\nARC — 스크립트 0~120도")
    check("start angle", num(arc, 50), 0)
    check("end angle", num(arc, 51), 120)
    check("radius", num(arc, 40), 1000 / 3)

    # ── TEXT: alignment modes and the second alignment point ───────────────
    texts = {e["codes"][1][0]: e for e in entities if e["type"] == "TEXT"}

    centre = texts["CENTER"]
    print("\nTEXT 'CENTER' — CM (가운데/중간), 위치 (1000, 500)")
    check("horizontal mode (72)", num(centre, 72), 1)   # 1 = center
    check("vertical mode (73)", num(centre, 73), 2)     # 2 = middle
    check("alignment pt x (11)", num(centre, 11), 1000)
    check("alignment pt y (21)", num(centre, 21), 500)
    check("height", num(centre, 40), 80)

    corner = texts["corner"]
    print("\nTEXT 'corner' — LT (왼쪽/위), 위치 (0, 0)")
    check("horizontal mode (72, 생략 = 왼쪽)", num(corner, 72, default=0), 0)
    check("vertical mode (73)", num(corner, 73), 3)     # 3 = top
    check("alignment pt x (11)", num(corner, 11), 0)
    check("alignment pt y (21)", num(corner, 21), 0)

    # ── Donut: two half-circle bulges at constant width ────────────────────
    donut = next(e for e in entities
                 if e["type"] == "LWPOLYLINE" and e["codes"][42])
    print("\nDONUT — 내경 100 / 외경 200, 중심 (1000, 1500)")
    check("정점 수", num(donut, 90), 2)
    check("closed flag (70)", num(donut, 70), 1)
    check("bulge 0 (반원)", float(donut["codes"][42][0]), 1)
    check("bulge 1 (반원)", float(donut["codes"][42][1]), 1)
    # Per-vertex widths are 40/41, but LWPOLYLINE collapses them into a single
    # group 43 when every vertex shares one — the case for a donut.
    width = donut["codes"][43] or donut["codes"][40]
    check("width (43 상수폭)", float(width[0]), 50)     # (200 - 100) / 2
    check("중심선 좌단", num(donut, 10, 0), 1000 - 75)  # (100 + 200) / 4
    check("중심선 우단", num(donut, 10, 1), 1000 + 75)

    # ── polygon: a closed polyline, first point not repeated ───────────────
    hexagon = next(e for e in entities
                   if e["type"] == "LWPOLYLINE" and not e["codes"][42]
                   and num(e, 90) == 6)
    print("\nPOLYGON 육각형 — 닫힌 폴리라인")
    check("정점 수", num(hexagon, 90), 6)
    check("closed flag (70)", num(hexagon, 70), 1)
    # A closed polyline stores each corner once; the closing edge is implied.
    # Repeating the first point would leave a zero-length segment behind.
    check("첫 점 x", num(hexagon, 10, 0), 2400)
    check("끝 점 x (첫 점과 달라야 함)", num(hexagon, 10, 5), 2150)

    # ── Dimensions: indistinguishable from ones AutoCAD drew itself ────────
    #
    # Annotation belongs to the drawing, so the test is not "we set nothing" but
    # "we end up with exactly what AutoCAD's own command ends up with". Those
    # differ: when the dim system variables have been changed away from the
    # named style — typing DIMSCALE 100 does that, and does not touch the style —
    # DIMLINEAR stamps the difference onto what it draws. A dimension built
    # through the API does not, unless it is made to, and then comes out at the
    # old scale next to a hand-drawn one at the new scale.
    #
    # smoke.ps1 draws that control dimension out at x=9000..10000, clear of
    # everything in the fixture, so it can be told apart by coordinates.
    all_dims = [e for e in entities if e["type"] == "DIMENSION"]
    control = [e for e in all_dims if num(e, 10) >= 5000]
    dims = [e for e in all_dims if num(e, 10) < 5000]

    style_names = " ".join(v for c, v in pairs if c == 2)
    print(f"\nDIMENSION {len(dims)}개 + 대조군(DIMLINEAR) {len(control)}개")
    if len(dims) != 3:
        print(f"  FAIL 치수 개수: {len(dims)} (기대 3)")
        failures.append("dimension count")
    else:
        print("  OK   치수 개수: 3")

    def overrides(entity):
        """The entity's XDATA, in file order — its dimension style overrides."""
        for i, (code, _) in enumerate(entity["seq"]):
            if code == 1001:
                return entity["seq"][i:]
        return []

    if len(control) != 1:
        print(f"  FAIL 대조군 DIMLINEAR 를 찾지 못함 ({len(control)}개)")
        failures.append("control dimension missing")
    else:
        expected = overrides(control[0])
        mismatched = [e for e in dims if overrides(e) != expected]
        summary = "없음" if not expected else str([v for c, v in expected if c == 1070])
        if mismatched:
            print(f"  FAIL 치수 {len(mismatched)}개가 DIMLINEAR 와 다른 스타일 재지정을 가짐")
            print(f"       DIMLINEAR: {expected}")
            print(f"       llmdwg   : {overrides(mismatched[0])}")
            failures.append("dimension overrides differ from DIMLINEAR")
        else:
            print(f"  OK   스타일 재지정이 DIMLINEAR 와 동일 (재지정: {summary})")

    if "ESC_DIM" in style_names or "LLMDWG_DIM" in style_names:
        print("  FAIL 치수용 DIMSTYLE을 새로 만들고 있음")
        failures.append("dimension styles were minted")
    else:
        print("  OK   DIMSTYLE 신규 생성 없음")

    print()
    if failures:
        print(f"실패 {len(failures)}건: {failures}")
        return 1
    print("DXF 구조 검증 통과")
    return 0


if __name__ == "__main__":
    if len(sys.argv) != 2:
        print(__doc__)
        sys.exit(2)
    sys.exit(main(sys.argv[1]))
