"""Independent expectation for AutoCAD model space, retaining preview-to-CAD indices."""
import copy
import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from native_symbols import symbol
from layouts import pt, Params, layouts, NOTE


def native_sheet(slot, source):
    target = copy.copy(source)
    target.blocks = source.blocks.copy()
    target.items = []
    target.sources = []
    target.text_origins = {}
    remap = {}
    chains = {a:(b,x,o,r,v,h) for a,b,x,o,r,v,h in source.dim_specs}
    i = 0
    while i < len(source.items):
        remap[i] = len(target.items)
        if i in chains:
            stop, stations, origin, row, vertical, height = chains[i]
            def at(x, y):
                return pt(y,x) if vertical else pt(x,y)
            for j,(a,b) in enumerate(zip(stations,stations[1:])):
                # AutoCAD is free to relocate the along-axis component of group 10.
                target.sources.append(stop-len(stations)+1+j)
                target.items.append([(0,"DIMENSION"),(8,NOTE),(13,at(a,origin)),(14,at(b,origin)),
                    (10,at((a+b)/2,row)),(42,b-a),(50,math.pi/2 if vertical else 0),
                    (3,"PN-MM-"+str(height))])
            i = stop
            continue
        sym = symbol(slot,source.items,i)
        target.sources.append(i)
        if sym:
            count,insert,members = sym
            name = dict(insert)[2]
            if target.blocks.setdefault(name,members) != members:
                raise ValueError("Changing definition "+name)
            target.items.append(insert)
            i += count
        else:
            if dict(source.items[i])[0] == 'TEXT':
                target.text_origins[len(target.items)] = i
            target.items.append(source.items[i])
            i += 1
    def mapped(tag):
        return dict(tag,index=remap[tag["index"]])
    target.edit=mapped(source.edit)
    target.windows=list(map(mapped,source.windows))
    target.dim_specs=[]
    return target


if __name__ == "__main__":
    import itertools
    from layouts import WINDOW_WIDTHS, STOREY_HEIGHTS, SETBACKS
    from pack import ORDER, dimension_chains
    from collections import Counter
    for w,h,d in itertools.product(WINDOW_WIDTHS,STOREY_HEIGHTS,SETBACKS):
        bundle=layouts(Params(w,h,d))
        for slot,key in enumerate(ORDER):
            source=bundle[key]
            dimension_chains(source)
            target=native_sheet(slot,source)
            counts=Counter(dict(e)[0] for e in target.items)
            assert counts['DIMENSION']==(11,9,12,15,10)[slot], (key,counts)
            assert target.items[target.edit['index']]==source.items[source.edit['index']]
            assert counts['INSERT']==(28,0,30,6,8)[slot], (key,counts)
            assert all(dict(e)[42]>0 for e in target.items if dict(e)[0]=='DIMENSION')
    print("PASS measured dimensions, symbols, edit target and preview correspondence in 210 variants")
