# 通用设计与模型温度

## 第一次用

1. 双击便携版的 `PlotNib.exe`，选「开始新设计」，指定一个新工程的目录。旧项目沿用原记录。需要房建五图时，展开「选用模板」。
2. 选助手。使用已登录的 Codex CLI、agy 时，直接展开「让 AI 根据项目简述生成问题」。要手动调整模型温度，点网页右上角「添加模型」。这个操作只添加连接信息，尚未调用模型。图纸会审时也能从「设计流程」页添加，同一个本机服务中的会审页会刷新助手列表。
3. 根据项目说明哪些条件固定，哪些可以比较。先删去姓名、密钥、文件路径和不必要的资料。核对发送范围后生成问题，也可以直接填写项目名称，用本地流程输入设计目标和固定条件。
4. 核实依据，进入「设计参数」。每项都默认保留。可勾选允许变动的选择题，或全部保持不变，只请 AI 提出不同的实现思路。核对「查看本次发送的项目内容」，再点「生成备选方案」。本轮只发出一个生成请求，最多返回三个备选。
5. 比较构思、具体参数变化和代价。「选择此方案」只填入参数，点击「恢复本轮基准」可以撤销。手动改动参数或调整范围会取消旧方案的选中状态，重新生成时旧版本仍可查。选好后点击「确认参数」，再由助手读取同一项目继续。不同 AI 可读取同一份「当前设计任务单」。

可以这样描述，具体约束以自己的项目为准。

> 设计一套可拆卸的检修平台。设备外廓、安装孔位和检修通道固定。请先查明还缺哪些数据，比较不同的支撑形式、拆装顺序和维护空间。先不画施工图。

## 按需找资料

「自主构思」不添加方向提示。助手只需问影响设计的未知条件。可以返回开放题，也可以不追问。缺资料时，点「查资料」让助手自行选择网站，或只查论文题录。不开启检索时不发搜索请求。按[找资料](../../skills/plotnib/references/lookup.md)查看来源、复用缓存、只带入选中的短摘要。

## 什么时候调温度

| 使用场景 | 建议做法 |
|---|---|
| 判断要问哪些问题 | 不熟悉模型时保留默认。支持温度的接口可以先用 0.3 试填问卷。 |
| 在约束下找新思路 | 先锁定关键条件。支持温度时可以试 0.8，观察构思和格式是否稳定，再单独调整。 |
| 比较温度的影响 | 固定模型、问题和输入，选择「自主构思」或同一个构思角度。不同客户端的温度数值没有统一刻度。 |
| Codex CLI、agy、普通自定义客户端 | 没有声明温度能力时，网页不显示温度输入框。「自动换角度」会换一种提问侧重点。推理强度和温度分开管理。 |
| 修改 CAD、执行校核、交叉审阅 | 不传创意温度。讨论方案时可设置，执行计划和审核保持各自独立。 |

留空表示请求中省略温度字段。填 0 会发送数字 0，不能保证逐字重现。温度控制文本采样，不自动保证几何可行、方案互异或满足规范。复用已确认的设计任务单和工作副本才能稳定沿用参数。

「已发送」只表示这一字段随请求送出且返回结果通过本地检查。服务端可能忽略或限制参数。接口拒绝请求时，工作台不会自动重试、移除参数或切换服务。先核对模型和推理设置，再决定是否留空重试。用户的 AI 客户端、图像模型和全局配置均不随之改变。

## 连接自己的模型

「添加模型」只接受模型编号，不接收密钥或任意地址。查看服务文档，确认所选模型和推理方式接受温度后再勾选。未勾选时仍可正常发起模型请求。可勾选「下载此模型配置」保存一份不含密钥值的文件。下次在启动器点「选择 AI 配置」，选自己的文件再进入项目。

| 连接方式 | 使用条件 | 有能力声明时写入的字段 |
|---|---|---|
| Ollama 本机 | 已启动本地服务并装好模型，默认 11434 端口 | `options.temperature` |
| LM Studio 本机 | 已加载模型并启动兼容服务，默认 1234 端口 | `temperature` |
| OpenAI Chat Completions、Responses | 启动工作台前提供 `PLOTNIB_OPENAI_KEY`。API 权限与客户端登录分别管理。 | `temperature` |
| Gemini generateContent | 启动前提供 `PLOTNIB_GEMINI_KEY`，填写模型短名。部分新模型已弃用温度。 | `generationConfig.temperature` |
| 自有兼容服务 | 用启动器载入可信清单，按实际服务选择协议、地址和限制 | 跟随声明的协议 |
| 自有标准输入程序 | 只接受本人审核过的本地程序，显式声明支持后由该程序继续传给模型 | `sampling.temperature` |

云服务可能单独收费。仅使用自己获授权的服务和资料。若通过 PowerShell 临时配置密钥，在解压后的 PlotNib 程序目录执行下面的示例。弹框只输入自己的 API 密钥，避免把它写在命令或项目里。需要 Gemini 时将变量名换为 `PLOTNIB_GEMINI_KEY`。

```powershell
$inputKey = Read-Host '输入本次会话的 API 密钥' -AsSecureString
$launcher = [System.Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath '.\PlotNib.exe').Path)
$launcher.UseShellExecute = $false
$launcher.EnvironmentVariables['PLOTNIB_OPENAI_KEY'] = [System.Net.NetworkCredential]::new('', $inputKey).Password
try {
    [void][System.Diagnostics.Process]::Start($launcher)
} finally {
    $launcher.EnvironmentVariables.Remove('PLOTNIB_OPENAI_KEY')
    $inputKey.Dispose()
}
```

模型能力和接入方式随版本变化。可查阅 [Codex 配置](https://developers.openai.com/codex/config-reference/)、[agy 命令](https://antigravity.google/docs/cli/reference/)、[OpenAI 采样参数](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create)、[Gemini 参数变化](https://ai.google.dev/gemini-api/docs/gemini-3)、[Ollama Chat](https://docs.ollama.com/api/chat) 和 [LM Studio 兼容接口](https://lmstudio.ai/docs/developer/openai-compat/chat-completions)。

## 高级配置

仅以下情况需要手写文件。自有服务使用对应协议的完整端点。非回环地址要求 HTTPS，不允许地址中写密钥、查询参数或用户信息。环境变量名须符合 `PLOTNIB_..._KEY`，仅在调用时读取。可在一个清单中声明多个服务。模型未明确支持温度时删除整个 `temperature` 字段。

```json
{
  "localmodel": {
    "label": "我的兼容模型",
    "provider": "chat",
    "endpoint": "http://127.0.0.1:1234/v1/chat/completions",
    "model": "my-loaded-model",
    "temperature": [0, 1.2]
  }
}
```

`provider` 支持 `chat`、`responses`、`ollama`、`gemini`。模型能力范围位于 0 至 2 之间，可按实际接口收窄。清单可以含可执行路径，务必仅加载自编或经审核的文件。程序不从项目、图纸、模型回复里自动寻找客户端清单。

通过 CLI 调用时，先读取最新版本。下列命令独立示范参数形式，目录、版本和文件名应替换为实际值。每次对外发送前确认资料范围。

```powershell
$py = '.\runtime\python.exe'
$tool = 'tools/live/design.py'
$project = 'D:\CAD\机架方案\PlotNib协作'
& $py -I -B -X utf8 $tool --root $project status --brief
& $py -I -B -X utf8 $tool --root $project generate --rev 0 --client localmodel --profiles model.json --send brief.txt --temperature 0.3
& $py -I -B -X utf8 $tool --root $project explore --rev 2 --client localmodel --profiles model.json --send choices.json --temperature 0.8 --angle auto
& $py -I -B -X utf8 $tool --root $project plan --rev 4
```

`explore` 的输入包含当前问卷的完整 `answers` 和允许调整的编号列表 `vary`，例如 `{"answers":{"goal":"比较不同的气流组织","fixed":"保留现有设备接口"},"vary":[]}`。实际可勾选的参数由 `status` 的 `flexible` 提供。已核实依据的建议、未解决的冲突、数字型选项、数值题和文本题均不开放。角度支持 `default`、`auto`、`workflow`、`service`、`modular`、`resources`、`adapt` 和 `context`。

网页经确认发送项目名、简述、参数标签和值、开放选项、上一批方案名和构思要求。仅在选取外部参考后，附带最多三条未核标题和简述。不会附带整图、未选资料、规范原文或会审记录。生成问题与生成备选各自确认。只讨论已有图纸时，按直连会审中的选区与意见范围发送。

`plan` 导出 `plotnib/design-brief/1`。后续客户端按已确认参数准备示意图，用户确认后再调用相应的 CAD 工具处理独立副本。通用流程没有预设图纸张数或专业构件。它不替代结构、机械、暖通等专业的计算和审查。
