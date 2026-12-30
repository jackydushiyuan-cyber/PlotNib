"""Build a local task page with no CDN. The optional GPL DWG reader must be supplied explicitly."""
import argparse,base64,gzip,hashlib,json,tarfile
from pathlib import Path
WEB=Path(__file__).resolve().parent
def read(n):return (WEB/n).read_text(encoding='utf8')
def gz(data):return base64.b64encode(gzip.compress(data,compresslevel=8,mtime=0)).decode('ascii')
def payload(tgz=None):
    license_text='Lucide 1.8.0\n'+read('vendor/LUCIDE-LICENSE.txt')
    assets=''
    if tgz:
        digest=hashlib.sha256(Path(tgz).read_bytes()).hexdigest()
        if digest!='c553fde618adc6bd030cc2d951c403e6a2602d60a48f08f39b3fe7bfa744903b':raise ValueError('Expected original @mlightcad/libredwg-web 0.9.15 npm archive')
        with tarfile.open(tgz,'r:gz') as f:
            def piece(k):return f.extractfile('package/'+k).read()
            runtime=piece('wasm/libredwg-web.js').decode()
            sdk=piece('dist/libredwg-web.js').decode()
            imports='import createModule from "../wasm/libredwg-web.js";\nimport { default as default2 } from "../wasm/libredwg-web.js";'
            if imports not in sdk:raise ValueError('unexpected module layout')
            # A single classic Worker also works from file: opaque origins in WebKit.
            sdk=sdk.replace(imports,'').rsplit('\nexport {',1)[0]
            runtime=runtime.replace('export default createModule;','').replace('import.meta.url','self.location.href')
            js,em=read('bindings.js').split('// ---- emval ----')
            runtime=runtime[:runtime.index('function createJsInvoker(')]+js+runtime[runtime.index('function craftInvokerFunction('):]
            runtime=runtime[:runtime.index('var captures={toValue:Emval.toValue}')]+em+runtime[runtime.index('var functionName=' + chr(96)+'methodCaller<'):]
            assert 'new Function(' not in runtime
            worker='"use strict";\n'+runtime+'\n'+sdk+'\n'+read('decode.js')
            assets=gz(worker.encode())+'.'+gz(piece('wasm/libredwg-web.wasm'))
        license_text+='\n\n@mlightcad/libredwg-web 0.9.15 · GPL-3.0\nMLight Lee & GNU LibreDWG contributors\nhttps://github.com/mlightcad/libredwg-web\nhttps://www.npmjs.com/package/@mlightcad/libredwg-web/v/0.9.15\nPlotNib offline build 2026-12-20: combined JS modules, static Embind adapters, local worker. WebAssembly unchanged.\n'+read('vendor/COPYING.GPLv3')
    styles='\n'.join(read(k) for k in ['style.css','trial.css','symbols.css'])
    code='const PlotNibPage=(()=>{\n"use strict";\nconst sheetStyle='+json.dumps(styles)+',glyphs='+read('vendor/lucide.json')+';\n'
    code+='const winStyle='+json.dumps(read('windows.css'))+';\n'
    code+='\n'.join(read(k+'.js') for k in ['geometry','view','tasks','project','criteria','trial','trial-ui','symbols','workspace','window-criteria','windows'])
    if not tgz:
        code=code.replace("action('open','打开 DWG'","action('open','打开快照'").replace('打开一张 DWG','打开 CAD 协作快照').replace('可直接拖入，或在 CAD 中运行 DWGTASK。','拖入 DWGCONTEXT 导出的 JSON，或在 CAD 中运行 DWGTASK。').replace('accept=".dwg,.json"','accept=".json"')
    code+="""
return (element,settings={})=>{
  if(settings.context?.Format!=='plotnib/window-review/1')return new Workspace(element,settings);
  return winReadEvidence(settings.raw,settings.reportSha)
    .then(context=>new WindowReviewPage(element,{...settings,context}))
    .catch(()=>{element.textContent='核查数据与原报告不符或当前浏览器无法校验。请重新导出，使用支持本地校验的浏览器打开。'});
};
})();
"""
    if '</script' in code.lower():raise ValueError('unsafe script token')
    slots='<script type="application/json" id="dwg-session">null</script>\n<script type="text/plain" id="dwg-licenses">'+license_text.replace('<','&lt;')+'</script>\n<script type="text/plain" id="dwg-worker">'+assets+'</script>'
    return slots,code
def standalone(tgz=None):
    slots,code=payload(tgz)
    policy="default-src 'none'; img-src data: blob:; script-src 'unsafe-inline' blob:; style-src 'unsafe-inline'; worker-src blob:; object-src 'none'; base-uri 'none'; form-action 'none'"
    if tgz:policy=policy.replace("'unsafe-inline' blob:", "'unsafe-inline' 'wasm-unsafe-eval' blob:")
    return ('<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">'+
            '<meta http-equiv="Content-Security-Policy" content="'+policy+'"><meta name="dwg-report-sha256" content=""><title>图纸协作 · PlotNib</title><style>body{margin:0;background:white}</style></head><body>'+
            '<main id="cad"></main><noscript>请启用浏览器脚本。</noscript>'+slots+'<script>\n'+code+
            "\ntry{const raw=document.getElementById('dwg-session').textContent;PlotNibPage(document.getElementById('cad'),{standalone:true,demo:document.documentElement.hasAttribute('data-demo'),raw,reportSha:document.querySelector('meta[name=dwg-report-sha256]').content,context:JSON.parse(raw)});}catch{document.getElementById('cad').textContent='协作文件解析失败，请重新导出。'}"+
            '\n</script></body></html>')
def demo():
    # Only the reviewed, synthetic data ships in the standalone example.
    raw=(WEB.parent/'tests/bridge/demo.json').read_bytes()
    d=json.loads(raw)
    if d.get('Format')!='plotnib/window-review/1' or d.get('ProjectId')!='a'*64:
        raise ValueError('Expected synthetic review fixture')
    sha=hashlib.sha256(raw).hexdigest()
    data=raw.decode('utf8').replace('<','\\u003c').replace('>','\\u003e').replace('&','\\u0026')
    if b'\r' in raw or data.encode('utf8')!=raw:
        raise ValueError('Preserve LF and JSON-safe text in the demonstration fixture')
    project=(WEB.parent/'tests/design/project.json').read_bytes()
    if json.loads(project).get('id')!='pSynthetic':
        raise ValueError('Expected a synthetic specification project')
    encoded=base64.b64encode(project).decode('ascii')
    return (standalone().replace('<html lang="zh-CN">','<html lang="zh-CN" data-demo>')
            .replace('<main id="cad">','<script type="text/plain" id="demo-spec">'+encoded+'</script><main id="cad">')
            .replace('name="dwg-report-sha256" content=""','name="dwg-report-sha256" content="'+sha+'"')
            .replace('id="dwg-session">null</script>','id="dwg-session">'+data+'</script>'))
if __name__=='__main__':
    args=argparse.ArgumentParser()
    args.add_argument('output',type=Path)
    args.add_argument('--decoder',type=Path)
    args.add_argument('--demo',action='store_true',help='Build a standalone synthetic window report')
    a=args.parse_args()
    a.output.parent.mkdir(parents=True,exist_ok=True)
    if a.demo and a.decoder:args.error('The synthetic demo does not load a DWG decoder.')
    a.output.write_text(demo() if a.demo else standalone(a.decoder),encoding='utf8',newline='\n')
    print(a.output,a.output.stat().st_size)
