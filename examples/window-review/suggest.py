"""Read-only correspondence suggestions for pre-aligned, horizontal window spans.

Inputs have no drawing handles or object identity. Output indices are valid only
for these two ordered lists. An exact match still requires user confirmation.
"""
from dataclasses import dataclass
from math import isfinite
from collections import Counter

@dataclass(frozen=True)
class Span:
    left: float
    right: float
    ratio: float
    mirrored: bool
    # A caller must verify the floor, wall axis, and view registration.
    scope: str

def suggest(plan, front, *, tolerance=.01):
    if not isfinite(tolerance) or tolerance < 0:
        raise ValueError('Invalid length tolerance')

    def usable(w):
        return (isinstance(w.scope,str) and bool(w.scope.strip()) and w.mirrored is False
                and all(isfinite(x) for x in (w.left,w.right,w.ratio))
                and w.right > w.left and 0 < w.ratio < 1)

    def corresponds(a,b):
        return (usable(a) and usable(b) and a.scope==b.scope
                and abs(a.left-b.left)<=tolerance and abs(a.right-b.right)<=tolerance
                and abs(a.ratio-b.ratio)<=1e-5)

    linked = [[j for j,b in enumerate(front) if corresponds(a,b)] for a in plan]
    references = Counter(j for choices in linked for j in choices)
    pairs, pending = [], []
    for i, choices in enumerate(linked):
        if len(choices)==1 and references[choices[0]]==1:
            pairs.append((i,choices[0]))
        else:
            reason = 'unsupported' if not usable(plan[i]) else ('ambiguous' if choices else 'unmatched')
            pending.append((i,reason))
    used = {j for _,j in pairs}
    return dict(suggestions=pairs, pending=pending,
                unresolvedFront=[j for j in range(len(front)) if j not in used])
