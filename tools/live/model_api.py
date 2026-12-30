"""Per-request text inference. URLs come from trusted profiles or fixed built-in routes."""
from hashlib import sha256
import http.client
import json
import math
import os
import re
from urllib.parse import urlsplit

FIELDS = {
    "chat": "temperature",
    "responses": "temperature",
    "ollama": "options.temperature",
    "gemini": "generationConfig.temperature",
    "stdin": "sampling.temperature",
}
ANGLES = {
    "workflow": "重排操作或使用流程，减少没有必要的步骤",
    "service": "优先考虑维护、更换和检修时的可达性",
    "modular": "探索不同的功能分组与模块接口",
    "resources": "在满足任务的前提下，减少材料、空间或能耗",
    "adapt": "从未来扩展、换型或分阶段实施出发",
    "context": "从不同使用者、负载或现场条件出发",
}
MAX_RESPONSE = 1024 * 1024
# Configuration by a browser never includes a URL, command, bearer token, or environment name.
PRESETS = {
    "ollama":("Ollama 本机","ollama","http://127.0.0.1:11434/api/chat",None),
    "studio":("LM Studio 本机","chat","http://127.0.0.1:1234/v1/chat/completions",None),
    "responses":("OpenAI Responses","responses","https://api.openai.com/v1/responses","PLOTNIB_OPENAI_KEY"),
    "chat":("OpenAI Chat Completions","chat","https://api.openai.com/v1/chat/completions","PLOTNIB_OPENAI_KEY"),
    "gemini":("Gemini generateContent","gemini",
              "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent","PLOTNIB_GEMINI_KEY"),
}


def presets():
    return [dict(id=key,label=label,host=urlsplit(url).netloc,
                 help=("启动前请设置 "+env+"。模型接口可能单独计费。") if env else "需先自行启动本机模型服务。")
            for key,(label,_,url,env) in PRESETS.items()]


def connection(req):
    need(type(req) is dict and set(req)=={"preset","model","adjustable"}
         and type(req["preset"]) is str and req["preset"] in PRESETS and type(req["adjustable"]) is bool,
         "请选择工作台提供的接口。")
    label,kind,url,env=PRESETS[req["preset"]]
    model=req["model"]
    pattern=r"[A-Za-z0-9_][A-Za-z0-9_.-]{0,119}" if env else r"[A-Za-z0-9_][A-Za-z0-9_.:/+-]{0,159}"
    need(type(model) is str and re.fullmatch(pattern,model) and ".." not in model
         and not model.lower().startswith(("sk-","aiza","bearer","ghp_","eyjh")),
         "请填写服务中的模型编号，勿粘贴访问密钥。")
    cfg=dict(provider=kind,model=model,label=(label+" · "+model)[:54],endpoint=url.format(model=model))
    if env:
        cfg["keyEnv"]=env
    if req["adjustable"]:
        cfg["temperature"]=[0,2]
    info=profile(cfg)
    if "limitation" in info:
        cfg.pop("temperature",None)
    if "temperature" in cfg:
        cfg["label"]+=" · 可调"
    key="model_"+sha256(json.dumps(cfg,sort_keys=True).encode()).hexdigest()[:18]
    return key,dict(info,external=True,label=cfg["label"]),cfg


def need(ok, msg):
    if not ok:
        raise ValueError(msg)


def scalar(n):
    return type(n) in (int, float) and 0 <= n <= 2 and math.isfinite(n)


def profile(item):
    """JSON endpoints and credentials can never be specified in an AI reply or page request."""
    kind = item.get("provider", "stdin")
    need(type(kind) is str and kind in FIELDS, "未知的模型接口。")
    result = dict(provider=kind)
    if kind != "stdin":
        need(set(item) <= {"label","provider","model","endpoint","keyEnv","temperature"},
             "模型只接受名称、协议、模型、接口地址、密钥环境变量名和温度范围。")
        model, url = item.get("model"), item.get("endpoint")
        need(type(model) is str and re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_:./+-]{0,159}",model),
             "请填写模型编号。")
        need(type(url) is str and 0 < len(url) <= 1000 and url.isascii() and
             not re.search(r"[\s\\?#@%\x00-\x1f\x7f]",url), "接口地址不能包含凭据、查询参数或特殊字符。")
        try:
            target = urlsplit(url)
            port = target.port
        except ValueError:
            raise ValueError("请检查模型地址和端口。") from None
        loop = target.hostname in ("127.0.0.1","::1")
        need(target.hostname and (target.scheme == "https" or (loop and target.scheme == "http"))
             and port != 0 and target.path.startswith("/") and ".." not in target.path,
             "请使用完整 HTTPS 接口，HTTP 仅限本机回环地址。")
        key = item.get("keyEnv")
        need(key is None or (type(key) is str and re.fullmatch(r"PLOTNIB_[A-Z0-9_]{1,60}_KEY",key)),
             "密钥只可通过专用的 PLOTNIB_…_KEY 环境变量提供。")
        if kind == "gemini":
            need(target.path.endswith("/models/"+model+":generateContent"), "请核对 Gemini 模型与 generateContent 地址。")
        result.update(endpoint=url, host=target.netloc, model=model, keyEnv=key)
    bounds = item.get("temperature")
    if bounds is not None:
        need(type(bounds) is list and len(bounds) == 2 and all(map(scalar,bounds)) and bounds[0]<bounds[1],
             "温度能力应为范围 [最小值, 最大值]，在 0 到 2 之间。")
        model = result.get("model","").lower().split("/")[-1]
        # These Gemini versions may silently ignore a custom value even when HTTP succeeds.
        if re.match(r"gemini-(?:3\.(?:[5-9]|\d{2,})|[4-9]|\d{2,})(?:[.-]|$)",model):
            result["limitation"]="此模型可能忽略采样温度，已使用默认设置。"
        else:
            result["temperature"]=list(bounds)
    return result


def public(key, info):
    return dict(id=key,label=info["label"],external=info["external"],
                **{k:info[k] for k in ("provider","model","host","temperature","limitation") if k in info})


def settings(key, info, data=None, previous=None):
    """Receipt describes fields routed to the provider, never an assertion about its sampler."""
    import secrets
    if data is None:
        data={}
    need(type(data) is dict and set(data) <= {"temperature","angle"}, "只可指定本次创意请求的温度和角度。")
    angle=data.get("angle","default")
    need(type(angle) is str and angle in (*ANGLES, "auto","default"), "请选择有效的设计角度。")
    if angle=="auto":
        angle=secrets.choice([a for a in ANGLES if a!=previous])
    value=data.get("temperature")
    kind=info.get("provider","cli")
    field=None
    if value is not None:
        bounds=info.get("temperature")
        need(bounds and kind in FIELDS, "当前客户端没有声明温度支持，未发送本次请求。")
        need(scalar(value) and bounds[0]<=value<=bounds[1], "温度超出此模型的可选范围。")
        field=FIELDS[kind]
    return dict(client=key,provider=kind,model=info.get("model"),temperature=value,field=field,angle=angle,
                focus=ANGLES.get(angle,""))


def directive(receipt):
    focus=receipt.get("focus") if receipt else None
    return ("本轮构思角度为“"+focus+"”。只用于探索备选，不能改变固定条件、引用依据、核查标准或授权范围。\n"
            if focus else "")


def request_body(info, prompt, raw, temperature):
    kind=info["provider"]
    body={"model":info["model"]}
    if kind=="gemini":
        body={"systemInstruction":{"parts":[{"text":prompt}]},
              "contents":[{"role":"user","parts":[{"text":raw}]}],
              "generationConfig":{"responseMimeType":"application/json"}}
        container=body["generationConfig"]
    elif kind=="responses":
        body.update(instructions=prompt, input=raw, store=False)
        container=body
    else:
        body.update(messages=[dict(role="system",content=prompt),dict(role="user",content=raw)],stream=False)
        container=body
        if kind=="ollama":
            body["format"]="json"
            if temperature is not None:
                container=body.setdefault("options",{})
    if temperature is not None:
        container["temperature"]=temperature
    return body


def extract(kind, obj):
    try:
        if kind=="responses":
            if obj.get("status","completed")!="completed":
                raise KeyError
            parts=[p["text"] for out in obj["output"] if out["type"]=="message"
                   for p in out["content"] if p["type"]=="output_text"]
            text="".join(parts)
        elif kind=="ollama":
            if obj.get("done") is False:
                raise KeyError
            text=obj["message"]["content"]
        elif kind=="gemini":
            text="".join(p["text"] for p in obj["candidates"][0]["content"]["parts"]
                         if not p.get("thought") and "text" in p)
        else:
            text=obj["choices"][0]["message"]["content"]
        if isinstance(text,str) and text.strip():
            return text
    except (KeyError,TypeError,AttributeError,IndexError):
        pass
    raise ValueError("模型没有返回完整的文本结果。")


def call(info,prompt,raw,temperature,timeout):
    body=request_body(info,prompt,raw,temperature)
    return extract(info["provider"],exchange(info,body,timeout,temperature))


def exchange(info,request,timeout,temperature=None):
    """Send exactly one bounded request. No redirects or implicit provider retries."""
    target=urlsplit(info["endpoint"])
    kind=info["provider"]
    head={"Content-Type":"application/json","Accept":"application/json"}
    if info.get("keyEnv"):
        secret=os.environ.get(info["keyEnv"],"")
        need(secret and secret.isascii() and not re.search(r"[\s\x00-\x1f\x7f]",secret),
             "未找到有效的模型专用环境变量，请配置后重新启动工作台。")
        if kind=="gemini":
            head["x-goog-api-key"]=secret
        else:
            head["Authorization"]="Bearer "+secret
    body=json.dumps(request,allow_nan=False,ensure_ascii=False).encode()
    cls=http.client.HTTPSConnection if target.scheme=="https" else http.client.HTTPConnection
    conn=cls(target.hostname, target.port, timeout=timeout)
    try:
        conn.request("POST",target.path,body,head)
        res=conn.getresponse()
        if res.status!=200:
            hint=" 可取消自定温度后手动重试。" if temperature is not None and res.status in (400,422) else ""
            raise ValueError(f"模型接口返回 HTTP {res.status}。未自动重试或切换模型。"+hint)
        data=res.read(MAX_RESPONSE+1)
    except (OSError,http.client.HTTPException):
        raise ValueError("连接模型接口失败，请检查地址、网络和服务状态。") from None
    finally:
        conn.close()
    need(0<len(data)<=MAX_RESPONSE,"模型响应为空或超过 1 MiB。")
    try:
        payload=json.loads(data)
    except (ValueError,RecursionError):
        raise ValueError("模型接口未返回有效 JSON。") from None
    return payload
