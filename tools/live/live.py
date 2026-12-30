"""Serve one authenticated PlotNib snapshot. The command line is the trust boundary."""
from http.server import ThreadingHTTPServer, BaseHTTPRequestHandler
from pathlib import Path
from urllib.parse import quote
import argparse
import json
import re
import runpy
import secrets
import sys
import time
import webbrowser
import threading

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE))
import jobs
import model_api
import design
from jobs import selected,require

def page(raw,seed=False):
    # Use installed viewer code only. Never execute HTML supplied by the project.
    view=runpy.run_path(str(jobs.ROOT/'web/set-view.py'))['standalone']()
    hook="const open=by('giveAI');"
    require(view.count(hook)==1 and "connect-src 'none'" in view,"请更新整套会审模板。")
    view=view.replace(hook,hook+"""
    window.dwgLiveComments=()=>{
        const text=packet();
        return text?(getBytes()?new TextDecoder().decode(getBytes()):text):'';
    };
    """)
    if seed:
        view=view.replace(hook, hook+"""
        fetch('seed').then(r=>r.blob()).then(b=>importReviewFile(new File([b],'comments.json')))
            .catch(()=>notify('初始意见未导入，请检查快照。'));
        """)
    require(not re.search(b'[<>&]',raw),'快照不能包含未转义的标记。')
    view=view.replace("connect-src 'none'","connect-src 'self'").replace(
        '<title>整套会审','<title>直连会审').replace('离线试改要求 AC1032。AC1027 请改用 DWGLIVE 独立后台试改。',
        '旧快照的离线试改受限。点击“交给助手”，直连模式按选区实际核查。')
    view=view.replace('</head>','<style>'+(HERE/'panel.css').read_text(encoding='utf8')+'</style></head>')
    view=view.replace('</body>','<script>'+(HERE/'panel.js').read_text(encoding='utf8')+'</script></body>')
    view=view.replace('name="set-sha256" content=""','name="set-sha256" content="'+jobs.digest(raw)+'"')
    return view.replace('id="set-snapshot">null','id="set-snapshot">'+raw.decode('utf8')).encode('utf8')


class Service(ThreadingHTTPServer):
    daemon_threads=False
    def __init__(self,queue,workflow,seed=None,custom=None):
        self.queue=queue
        self.flow=workflow
        self.seed=seed
        if seed:
            selected.core.Snapshot(queue.raw,seed)
        self.html=page(queue.raw,seed is not None) if queue else b''
        self.gen_lock=threading.Lock()
        self.clients=queue.clients if queue else jobs.assistants.profiles(custom)
        self.mounted=set()
        super().__init__(('127.0.0.1',0),Handler)
        self.host='127.0.0.1:'+str(self.server_port)
        self.origin='http://'+self.host
        self.prefix='/'+secrets.token_urlsafe(24)+'/'
        self.url=self.origin+self.prefix+('' if queue else 'design')

    def connect_model(self,req):
        key,info,cfg=model_api.connection(req)
        require(self.gen_lock.acquire(False),'助手正在处理其他请求。')
        try:
            require(key not in self.clients or
                    {k:v for k,v in self.clients[key].items() if k!="limitation"}==
                    {k:v for k,v in info.items() if k!="limitation"},'同名模型已存在，请检查本机配置。')
            require(len(self.mounted)<32 or key in self.mounted,'本次启动已添加 32 个模型。')
            self.clients={**self.clients,key:info}
            if self.queue:
                with self.queue.lock:
                    self.queue.clients=self.clients
            self.mounted.add(key)
            return dict(client=model_api.public(key,info),config={key:cfg})
        finally:
            self.gen_lock.release()


class Handler(BaseHTTPRequestHandler):
    timeout=10
    def log_message(self,*a): pass
    def send(self,value,kind='application/json',status=200,filename=None):
        body=value if isinstance(value,bytes) else selected.core.compact(value).encode()
        self.send_response(status)
        self.send_header('Content-Type',kind)
        self.send_header('Cache-Control','no-store')
        self.send_header('Content-Length',str(len(body)))
        self.send_header('X-Frame-Options','DENY')
        self.send_header('Referrer-Policy','no-referrer')
        self.send_header('X-Content-Type-Options','nosniff')
        self.send_header('Content-Security-Policy',"default-src 'none'; frame-ancestors 'none'; connect-src 'self'; img-src data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'; base-uri 'none'; form-action 'none'")
        if filename:
            self.send_header("Content-Disposition","attachment; filename*=UTF-8''"+quote(filename,safe=''))
        self.end_headers()
        self.wfile.write(body)
    def route(self,post=False):
        s=self.server
        if (self.headers.get_all('Host')!=[s.host] or not self.path.startswith(s.prefix)
                or self.headers.get('Origin',s.origin)!=s.origin):
            return self.send(dict(error="会审地址无效。"),status=403)
        path=self.path[len(s.prefix):]
        if post and (self.headers.get_all('Origin')!=[s.origin] or self.headers.get('X-PlotNib')!='1' or
                     self.headers.get_content_type()!='application/json' or 'Transfer-Encoding' in self.headers
                     or len(self.headers.get_all('Content-Length',[]))!=1):
            return self.send(dict(error='仅接受本机页面的请求。'),status=403)
        try:
            if post:
                length=int(self.headers['Content-Length'])
                require(0<length<=3*1024**2,"请求超过 3 MiB。")
                req=selected.core.parse(self.rfile.read(length))
                if path=='live-action' and s.queue: return self.send(s.queue.action(req))
                if path=='design-action': return self.send(s.flow.submit(req))
                if path=='design-connect': return self.send(s.connect_model(req))
                if path=='design-find':
                    require(s.gen_lock.acquire(False),'正在处理其他请求，请稍后再查。')
                    try:
                        return self.send(design.research.find(s.flow,s.clients,req,jobs.assistants))
                    finally:
                        s.gen_lock.release()
                if path in ('design-generate','design-explore'):
                    fields={'client','revision'} | ({'brief'} if path=='design-generate' else {'answers','vary'})
                    require(type(req) is dict and fields<=req.keys()<=fields|{'sampling','references'} and req['client'] in s.clients and
                            s.clients[req['client']]['external'],'请从可用 AI 客户端中选择。')
                    require(s.gen_lock.acquire(False),'正在等待助手，请稍后重试。')
                    try:
                        opts=dict(client=req['client'],sampling=req.get('sampling'),clients=s.clients,references=req.get('references'))
                        if path=='design-generate':
                            state=design.generate(s.flow,req['revision'],req['brief'],**opts)
                        else:
                            state=design.explore(s.flow,req['revision'],req['answers'],req['vary'],**opts)
                        return self.send(state)
                    finally:
                        s.gen_lock.release()
            elif path=='design-refs':
                return self.send(dict(engines=design.research.engines(s.clients),recent=design.research.recent(s.flow)))
            elif path=='design-clients':
                return self.send(dict(clients=[model_api.public(k,v) for k,v in s.clients.items() if v['external']],
                                      angles=model_api.ANGLES,providers=model_api.presets(),discovery=True))
            elif path=='' and s.queue: return self.send(s.html,'text/html; charset=utf-8')
            elif path=='live-state' and s.queue: return self.send(s.queue.state())
            elif path=='seed' and s.seed: return self.send(s.seed)
            elif path=='design': return self.send(s.flow.page().encode(),'text/html; charset=utf-8')
            elif path=='design-state': return self.send(s.flow.state())
            elif s.queue and re.fullmatch(r'files/[a-f0-9]{12}/[0-7]',path):
                _,id,index=path.split('/')
                name,raw=s.queue.download(id,int(index))
                return self.send(raw,'application/octet-stream',filename=name)
            return self.send(dict(error='没有此资源。'),status=404)
        except (ValueError,TypeError,KeyError,IndexError,OverflowError,RecursionError,OSError) as e:
            return self.send(dict(error=str(e)[:400] if isinstance(e,ValueError) else '请核对输入格式及文件状态。'),status=400)
    def do_GET(self): self.route()
    def do_POST(self): self.route(True)


def main():
    parser=argparse.ArgumentParser(description=__doc__,allow_abbrev=False)
    parser.add_argument('project',type=Path,help='PlotNib 主工程文件夹')
    parser.add_argument('--view',type=Path,help='指定 DWGSETVIEW 生成的快照 JSON，默认最近一次')
    parser.add_argument('--store',type=Path,help='任务数据库和设计流程文件夹')
    parser.add_argument('--library',type=Path,help='本地可信图库清单')
    parser.add_argument('--clients',type=Path,help='仅指定本人配置的可信客户端清单')
    parser.add_argument('--seed',type=Path,help='启动时装入匹配的选区意见')
    parser.add_argument('--open',action='store_true',help='使用默认浏览器打开')
    parser.add_argument('--design',action='store_true',help='只打开设计流程，无需 DWG')
    parser.add_argument('--hours',type=int,default=8,choices=range(1,25))
    args=parser.parse_args()
    project=args.project.absolute()
    snapshots=project/'.plotnib/project/tasks'
    view=args.view or max(snapshots.glob('set-view-p*.json'),key=lambda f:f.stat().st_mtime_ns,default=None)
    require(view or args.design,'请先在 CAD 用 DWGSETVIEW 导出一次整套会审。')
    raw=selected.core.read_once(str(view),45*1024**2) if not args.design else None
    store=args.store or project/'PlotNib协作'
    load=lambda p:selected.core.parse(selected.core.read_once(str(p),1024**2)) if p else {}
    seed=selected.core.read_once(str(args.seed),1024**2) if args.seed else None
    custom=load(args.clients)
    require(not args.design or not seed,'设计模式无需选区。')
    q=jobs.Queue(project,raw,store,load(args.library),custom) if raw else None
    try:
        with Service(q,design.Design(store),seed,custom) as srv:
            print(srv.url,flush=True)
            if args.open: webbrowser.open(srv.url)
            srv.timeout=1
            end=time.monotonic()+args.hours*3600
            while time.monotonic()<end: srv.handle_request()
    finally:
        if q: q.close()


if __name__=='__main__':
    try: main()
    except KeyboardInterrupt: pass
    except (ValueError,KeyError,OSError) as error: sys.exit(str(error))
