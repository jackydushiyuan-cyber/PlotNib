"""Explicit integration check. Uses copies only and the installed local PlotNib add-in."""
from pathlib import Path
import argparse, json, os, shutil, sys, tempfile
root=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(root/'tools'))
from core_console import run_console

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('console',type=Path)
    ap.add_argument('drawing',type=Path)
    ap.add_argument('report',type=Path)
    opt=ap.parse_args()
    import xml.etree.ElementTree as ET
    app=Path(os.environ['APPDATA'])/'Autodesk/ApplicationPlugins/PlotNib.bundle'
    dll=app/ET.parse(app/'PackageContents.xml').find('.//ComponentEntry').get('ModuleName')
    assert dll.is_file()
    g=Path(tempfile.mkdtemp(prefix='cad-clock-',dir=root/'build'))
    shutil.copyfile(opt.drawing,g/'job.dwg')
    shutil.copyfile(opt.report,g/'periods.json')
    def run(n,commands):
        file=g/f'{n}.scr'
        file.write_text('(setvar "FILEDIA" 0)\n_.NETLOAD\n"'+dll.as_posix()+'"\n'+commands+'\n_.QUIT\n_Yes\n',encoding='ascii')
        cmd=[str(opt.console),'/i',str(g/'job.dwg'),'/s',str(file)]
        result=run_console(cmd,g/f'{n}.log')
        print('run',n,'cleanup',result.cleanup,'exit',result.returncode,flush=True)
        assert result.returncode==0
        return result.text
    action='DWGTIME\n5\nperiods.json\nYES\nDWGTIME\n6\nYES\n_.QSAVE'
    for n in [1,2]:
        assert '已写入自定义属性' in run(n,action)
    run(3,'DWGTIME\n1\n(command "_.DXFOUT" (strcat (getvar "DWGPREFIX") "after.dxf") "16")')
    data=json.loads((g/'.plotnib/collaboration-time.json').read_text('utf-8-sig'))
    lines=(g/'after.dxf').read_text('utf8',errors='replace').splitlines()
    def values(tag):
        return [lines[i+2] for i,s in enumerate(lines) if s==tag]
    props=dict(zip(values('$CUSTOMPROPERTYTAG'),values('$CUSTOMPROPERTY')))
    assert props['PlotNib协作时段数']==str(len(data['Rows']))
    print('PASS',len(data['Rows']),props['PlotNib协作时长'],props['PlotNib项目最早记录'],g)

if __name__=='__main__':main()
