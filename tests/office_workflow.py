"""Run the five-drawing acceptance path, using an isolated build and a new temp folder.

Inputs are stock acadiso.dwt or an already verified fixture made by tests/office/make_office.py.
With --template and --brief, start with the real DWGOFFICE command and its project history.
No production DWG or installed bundle is used. AI responses are fixed plotnib/1 examples.
"""
import argparse, json, math, os, re, shutil, subprocess, sys, tempfile
from pathlib import Path
HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE))
import host
from host import check,digest,chain
from projects import sets,snapshot
from window_host import reports,verify_pages
KEYS=("plan","section","front","stair","roof")

def validated(path):
    doc=json.loads((path/"manifest.json").read_bytes())
    check(doc["format"]=="plotnib/office-fixture/1" and doc["units"]=="mm" and
          set(doc["sheets"])==set(KEYS) and len(doc["pairs"])==6,"Unexpected test manifest")
    for name in KEYS:
        s=doc["sheets"][name]
        source=path/"dwg"/(name+".dwg")
        check(s["reopened"] is True and not source.is_symlink() and digest(source)==s["sha256"],"Unverified input sheet")
        check(re.fullmatch("[1-9A-F][0-9A-F]{0,15}",s["edit"]["handle"]) and
              s["edit"]["type"]=="LINE" and all(type(k) is int and abs(k)<=500 for k in s["edit"]["delta"])
              and len(s["edit"]["delta"])==3 and s["edit"]["delta"][2]==0,"Invalid edit target")
    for a in doc["axes"].values():
        check(re.fullmatch(r"-?[0-9]+,-?[0-9]+,0(?:\|-?[0-9]+,-?[0-9]+,0)?",a),"Unsafe axes")
    for pair in doc["pairs"]:
        for k in ("plan","front"):
            check(re.fullmatch("[1-9A-F][0-9A-F]{0,15}",pair[k]),"Bad window handle")
    return doc

def compiler(root):
    csc=Path(os.environ["WINDIR"])/"Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    helper=root/"ClosedOffice.exe"
    modules="History Changes Journal Ledger Project ProjectRestore Worktrees ObjectLinks InheritedLinks".split()
    subprocess.run([str(csc),"/nologo","/codepage:65001","/target:exe","/out:"+str(helper),
                    "/reference:System.Runtime.Serialization.dll","/reference:System.Xml.Linq.dll",
                    *(str(host.ROOT/"src"/(m+".cs")) for m in modules),str(HERE/"ClosedOffice.cs")],
                   cwd=root,check=True,timeout=60)
    return helper

def check_line(sheet,info,factor):
    item=info["edit"]
    objects=snapshot(sheet,len(chain(sheet)))
    row=objects[item["handle"]]
    check(row["type"]=="LINE" and row["layer"]==item["layer"],"Wrong layer or edit target")
    points=row["parts"][0][1:]
    wanted=[item[k][i]+factor*item["delta"][i] for k in ("start","end") for i in (0,1)]
    check(len(points)==4 and all(math.isclose(v,w,abs_tol=.001) for v,w in zip(points,wanted)),
          f"Unexpected endpoints for {sheet.name}, got {points}, expected {wanted}")

def generated(root,console,template,brief,team):
    """Open the actual browser handoff and keep an untouched first project for comparison."""
    import office_start as start
    params=start.read_brief(start.local(brief))
    check(template.name.lower()=="acadiso.dwt","Use the stock metric template")
    sample=root/"generator";sample.mkdir()
    pinned=host.check_bundle(sample)
    blank=sample/"blank.dwg"
    choice=sample/"import.json"
    shutil.copyfile(template,blank)
    shutil.copyfile(brief,choice)
    saved={path:digest(path) for path in (template,blank,brief,choice)}
    loader='(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))'
    # PAGE should materialise exactly the tested standalone UI, even without the build directory.
    log=host.run(console,blank,"generate",["DWGOFFICE","PAGE","DWGOFFICE",str(choice),str(sample),"CREATE"],loader=loader)
    check("DWGOFFICE_PAGE " in log and "DWGOFFICE_CREATED " in log,"Native starter failed: "+log[-1400:])
    page,=(sample/"generate-temp/PlotNib-pages").glob("office-*.html")
    check(page.read_bytes()==(host.ROOT/"build/office-start.html").read_bytes(),"Embedded office UI is stale")
    folder,=sample.glob("Office-*")
    check(folder.parent.resolve()==sample.resolve() and not folder.is_symlink(),"Unexpected generator output")
    hashes,rows=start.confirm_project(folder,params,sample/"collaborate.html")
    check(all(digest(file)==sha for file,sha in {**saved,**pinned}.items()),"Generator altered an input")
    shutil.copytree(folder,team)
    p=start.Params(params["windowWidth"],params["floorHeight"],params["lobbySetback"])
    model=start.layouts(p)
    meta={k:{"sha256":hashes[k+".dwg"]} for k in KEYS}
    info={"sheets":meta,"pairs":[{"plan":r["PlanHandle"],"front":r["FrontHandle"]} for r in rows],
          "axes":{"plan":f"0,0,0|0,{p.setback},0","front":"0,900,0"},"parameters":params}
    return info,model,folder

def main():
    ap=argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--acad-root",type=Path,required=True)
    source=ap.add_mutually_exclusive_group(required=True)
    source.add_argument("--template",type=Path)
    source.add_argument("--fixtures",type=Path)
    ap.add_argument("--brief",type=Path,help="Test native project generation from office-brief/1 first")
    ap.add_argument("--check-set",action="store_true",help="Measure five published snapshots using the embedded review page checks (Node.js required)")
    args=ap.parse_args()
    if args.brief and not args.template:ap.error("--brief requires --template")
    console=(args.acad_root/"accoreconsole.exe").resolve(strict=True)
    check(os.name=="nt" and not str(console).startswith("\\\\"),"Use a local Windows host")
    root=Path(tempfile.mkdtemp(prefix="dt-office-")).resolve()
    print("Isolated office trial",root,flush=True)
    team=root/"team";seed=root/"seed";seed.mkdir()
    if args.brief:
        m,models,src=generated(root,console,args.template,args.brief,team)
    elif args.template:
        subprocess.run([sys.executable,"-I","-B","-X","utf8",str(HERE/"office/make_office.py"),
                        "--acad-root",str(args.acad_root),"--template",str(args.template),"--out-parent",str(root)],
                       check=True,timeout=1500)
        src,=root.glob("office-*")
    else:
        src=args.fixtures.resolve(strict=True)
    check(not str(src).startswith("\\\\"),"Only local generated fixtures")
    if not args.brief:
        m=validated(src);team.mkdir()
    meta=m["sheets"];helper=compiler(root)
    for k in KEYS:
        if not args.brief:shutil.copyfile(src/"dwg"/(k+".dwg"),team/(k+".dwg"))
        shutil.copyfile(team/(k+".dwg"),seed/(k+".dwg"))
    pinned=host.check_bundle(team)
    loader='(command "_.NETLOAD" (strcat (getvar "DWGPREFIX") "PlotNib.dll"))'
    measurements={}
    def run(folder,k,phase,steps,required):
        for f,sha in pinned.items():
            check(digest(f)==sha,"Changed build under test")
            if not (folder/f.name).exists():shutil.copyfile(f,folder/f.name)
            check(digest(folder/f.name)==sha,"Unexpected build in sample")
        measure=args.check_set and phase in ("initial","branch-roof","recheck","back-plan","redo-plan")
        if measure:steps=[*steps,"DWGSETVIEW","ALL"]
        output=host.run(console,folder/(k+".dwg"),phase,[*steps,'(princ "\\nOFFICE_END")'],loader=loader)
        for expected in [*required,"OFFICE_END"]:
            check(expected in output,f"{phase} missing {expected} in {folder / (phase+'.log')}\n{output[-1400:]}")
        if measure:
            files=re.findall(r'PLOTNIB_SET_VIEW_(?:JSON|HTML) (.+?)\.(?:json|html)\s*$',output,flags=re.M)
            check(len(files)==2 and files[0]==files[1],"Missing sheet-set export for "+phase)
            prefix=Path(files[0])
            check(prefix.parent==folder/".plotnib/project/tasks","Unexpected sheet-set export path")
            exported=Path(str(prefix)+".json")
            data=json.loads(exported.read_bytes())
            check({item["drawing"]["name"]:item["drawing"]["sha"] for item in data["drawings"]}==
                  {name+".dwg":digest(folder/(name+".dwg")) for name in KEYS},"Stale sheet-set export for "+phase)
            output_json=subprocess.check_output(["node",str(HERE/"set/checks.cjs"),"--workflow",str(exported),phase],timeout=30)
            measurements[phase]=json.loads(output_json)
        print("PASS",phase,flush=True)
        return output
    def originals():
        return all(digest(team/(k+".dwg"))==meta[k]["sha256"] for k in KEYS)
    axes=["front.dwg","L1-SOUTH",m["axes"]["plan"],m["axes"]["front"]]
    pair=m["pairs"][0];ids=[pair["plan"],pair["front"]]
    if args.brief:
        import office_start as start
        for k in KEYS:
            run(team,k,"generated-"+k,["DWGCONTEXT"],["PLOTNIB_CONTEXT"])
            sheet=team/(k+".dwg")
            model=models[k]
            rows=json.loads((src/"review.json").read_bytes())["Rows"]
            start.check_geometry(sheet,model,rows)
            expected=start.expected_shape(model.items[model.edit["index"]])
            handle,=[h for h,row in snapshot(sheet,1).items() if start.observed_shape(row)==expected]
            meta[k]["edit"]={**model.edit,"handle":handle}
        check(originals(),"Opening the generated set changed a DWG")
    setup=[] if args.brief else ["DWGPINIT","ALL","CREATE"]
    created=[] if args.brief else ["PLOTNIB_PROJECT p0001 sheets=5"]
    run(team,"plan","initial",[*setup,"DWGWINREVIEW",*axes,
        "DWGWINLINK",*axes,*ids,"LINK","DWGWINCHECK","DWGWTNEW","1","Trial","DWGPVERIFY"],
        [*created,"PLOTNIB_WINDOW_SUGGEST rows=6 exact=6",
         "PLOTNIB_WINDOW_LINK 1 ","PLOTNIB_WINDOW_CHECK total=1 current=1",
         "PLOTNIB_SET_VERIFY 1 sheets=5 issues=0","PLOTNIB_TREE p0001"])
    verify_pages(team)
    initial=reports(team)
    rows=initial["suggestions","p0001"][0]["Rows"]
    check({(r["PlanHandle"],r["FrontHandle"]) for r in rows}=={(r["plan"],r["front"]) for r in m["pairs"]},
          "Wrong office window mapping")
    check(all(r["Status"]=="exact" and abs(r["Plan"]["Right"]-r["Plan"]["Left"]-m["parameters"]["windowWidth"])<.01 for r in rows),
          "Wrong window width")
    branch=team/"PlotNib副本"/"Trial"
    check(originals() and sets(branch)[0]["Origin"]==sets(team)[0]["id"],"Worktree lost its origin")
    # Four authorized worktree-only responses. A local edit on the fifth drawing is independent.
    for k in ("plan","section","front","roof"):
        target=branch/(k+".dwg");edit=meta[k]["edit"]
        payload={"format":"plotnib/1","base":digest(target),"title":"sample-"+k,"operations":[
            {"op":"move","handle":edit["handle"],"by":edit["delta"][:2]}]}
        plan=root/(k+".json")
        plan.write_text(json.dumps(payload),encoding="utf8")
        extras=["DWGPCOMMIT","four-branch-drawings","DWGPVERIFY"] if k=="roof" else []
        run(branch,k,"branch-"+k,["DWGAPPLY",str(plan),"APPLY","DWGCONTEXT",*extras],
            ["PLOTNIB_APPLIED 1","PLOTNIB_CONTEXT",*(["PLOTNIB_PROJECT p0002 sheets=5 changed=4","links=1 stale=1 inherited=1"] if extras else [])])
        check(len(chain(target))==2 and chain(target)[-1]["Action"]=="AI 协作","AI provenance missing")
        check_line(target,meta[k],1)
        check(originals(),"The trial modified the parent before acceptance")
    branch_hashes={k:digest(branch/(k+".dwg")) for k in KEYS}
    for k in ("stair","roof","plan","section","front"):
        local=k in ("stair","roof")
        edit=meta[k]["edit"]
        if local:
            dx,dy=edit["delta"][:2]
            if k=="roof":dx,dy=-dx,-dy
            steps=[f'(command "_.MOVE" (handent "{edit["handle"]}") "" "_non" (list 0.0 0.0) "_non" (list {dx}.0 {dy}.0))']
            required=[]
            if k=="roof":
                steps+=["DWGWTMERGE","1","ALL"]
                required+=["PLOTNIB_REVIEW 1 ready=0 conflict=1"]
        else:
            steps=["DWGWTMERGE","1","ALL","APPLY"]
            required=["PLOTNIB_REVIEW 1 ready=1 conflict=0"]
        steps+=["DWGCOMMIT","local-"+k if local else "received-"+k,"DWGCONTEXT"]
        if k=="front":
            steps+=["DWGPCOMMIT","office-integration","DWGPVERIFY","DWGWINCHECK"]
            required+=["PLOTNIB_PROJECT p0002 sheets=5 changed=5","PLOTNIB_SET_VERIFY 2 sheets=5 issues=0",
                       "PLOTNIB_WINDOW_CHECK total=1 current=0 drift=0 conflict=0 stale=1"]
        run(team,k,"integrate-"+k,steps,required+["PLOTNIB_CONTEXT"])
        sheet=team/(k+".dwg")
        check_line(sheet,meta[k],-1 if k=="roof" else 1)
        check(bool(chain(sheet)[-1].get("Worktree"))!=(local),"Wrong receive receipt")
    check(len(sets(team))==2,"Expected a single integrated milestone")
    run(team,"plan","recheck",["DWGWINRELINK","1","KEEP",*ids,"RELINK","DWGWINCHECK","DWGPAGE","1","2","1","DWGPVERIFY"],
        ["PLOTNIB_WINDOW_RELINK 2 ","PLOTNIB_WINDOW_CHECK total=1 current=1","PLOTNIB_SET_PAGE","links=1 stale=0"])
    verify_pages(team)
    target_hashes={k:digest(team/(k+".dwg")) for k in KEYS}
    check(all(target_hashes[k]!=meta[k]["sha256"] for k in KEYS),"Expected five edited drawings")
    # In Core Console the active input cannot be closed and reopened like MDI.
    # Restore only between host sessions, then force real re-open of all ten results.
    for step,n in (("back",3),("redo",4)):
        subprocess.run([str(helper),step],check=True,cwd=root,timeout=90)
        history=sets(team)
        check(len(history)==n and history[-1]["Restored"]==history[n-3]["id"],"Broken restore chain")
        for k in KEYS:
            sheet=team/(k+".dwg")
            wanted=meta[k]["sha256"] if n==3 else target_hashes[k]
            check(digest(sheet)==wanted,"Bad restored file "+k)
            extra=["DWGWINCHECK","DWGPVERIFY"] if k=="plan" else []
            run(team,k,step+"-"+k,["DWGCONTEXT",*extra],["PLOTNIB_CONTEXT",*(
                [f"PLOTNIB_SET_VERIFY {n} sheets=5 issues=0","links=1 stale="+str(int(n==3))] if extra else [])])
            check(digest(sheet)==wanted,"Reopen changed file")
            check_line(sheet,meta[k],0 if n==3 else -1 if k=="roof" else 1)
    check(all(digest(branch/(k+".dwg"))==sha for k,sha in branch_hashes.items()),"Undo contaminated the working copy")
    check(len(sets(branch))==2,"Branch timeline changed")
    verify_pages(team)
    if args.brief:
        start.confirm_project(src,m["parameters"],team/"collaborate.html")
        for name in ["office-brief.json","review.json","review.html"]:
            check(digest(team/name)==digest(src/name),"The initial handoff was overwritten")
    else:validated(src)
    result={"nativeStart":bool(args.brief),"drawings":5,"pairCandidates":6,"confirmed":1,"aiWorktreeEdits":4,"explicitReceives":3,
            "independentEdits":1,"retainedLocalConflict":1,"projectRevisions":4,"restoredDrawingReopens":10,
            "basePreservedUntilReceive":True,"worktreePreserved":True,"bundle":pinned[team/"PlotNib.dll"]}
    if args.check_set:
        check(len(measurements)==5,"Missing measurement stage")
        result["setReview"]=measurements
    (root/"result.json").write_text(json.dumps(result,indent=2),encoding="utf8")
    print("PASS five-drawing trial",json.dumps(result),flush=True)

if __name__=="__main__":
    main()
