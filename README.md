<img src="client/Orb.png" alt="EIKO" width="82" align="right">

# EIKO Duplex

在一台 Windows 电脑上，用 **RTX 3080 20 GiB + RTX 2080 Ti 22 GiB** 运行 MiniCPM-o 5.5 Q4_K_M。客户端可以边听边说、打断播报、观察已打开的窗口。语音与视觉推理走本机回环地址。收到明确指令后直接执行工具，可随时取消。

[双卡引擎补丁](patches/README.md) · [完整架构](docs/architecture.md) · [实测与复算](benchmarks/README.md) · [桌面实验及失败记录](benchmarks/desktop.md) · [会话日志](docs/session_journal.md)

## 如何分配两张卡

```mermaid
flowchart LR
    A["Windows 麦克风"] --> G["本地网关 · 8797"]
    B["活动窗口或指定窗口"] --> G
    G --> S["WSL2 全双工服务 · 19095"]
    S --> V["3080 · 视觉编码"]
    S --> M["2080 Ti · 语音编码"]
    V --> L["MiniCPM-o 5.5 MoE<br/>按层切分 6∶4"]
    M --> L
    L --> T["3080 · 自回归 TTS"]
    T --> W["2080 Ti · Token2Wav"]
    W --> G
    G --> O["客户端播放与打断"]
    L --> F["结构化工具调用"]
    F --> D["窗口操作与回读"]
    D --> G
```

| 模块 | 实机放置 | 控制项 |
|---|---|---|
| 语言主干 | 两张卡按层分配 | `--split-mode layer --tensor-split 55,45 -ngl 99` |
| 视觉编码器 | 3080 | `Omni_BACKEND_DEVICE=CUDA0` |
| 音频编码器 | 2080 Ti | `MTMD_BACKEND_DEVICE=CUDA1` |
| 自回归语音模型 | 3080 | `SML_TTS_GPU=0` |
| 语音合成后端 | 2080 Ti | `SML_TOKEN2WAV_DEVICE=cuda:1` |

这里用的是加大显存的卡。不能据此推断常规 10 GiB + 11 GiB 版本也能运行同一配置。6∶4 只控制主干的分层权重，视觉、语音、缓存和桌面开销会另外占用显存。

## 实测摘要

| 项目 | 历史实测 |
|---|---:|
| 3080 整卡显存峰值 | 15,183 MiB |
| 2080 Ti 整卡显存峰值 | 12,884 MiB |
| 全机已用内存峰值 | 36.32 GiB |
| 1,746 个输入单元的耗时中位数 / P95 | 231.202 / 702.607 ms |
| 耗时超过 1 秒 | 15 / 1,746 |
| 输入 WAV 结尾至首个音频包，纯语音 | 1.486 s |
| 输入 WAV 结尾至首个音频包，语音加静态图 | 0.951 s |

两张卡的峰值发生在不同采样段。每种端到端回放仅一次，未含声卡最终播放延迟。单元耗时不能换算成对话首音或生成 token/s。历史测量横跨开发版本，未对当前提交做全量重测。

无需 GPU 即可复算数值，运行 `python benchmarks/recompute.py`。

## 从源码运行

### 1. 准备模型和引擎

使用 [OpenBMB 模型仓库](https://huggingface.co/openbmb/MiniCPM-o-5_5-gguf) 中的 Q4_K_M 和配套 audio、vision、tts、token2wav-gguf 组件。按 [文件清单](model-manifest.json) 中的相对路径放进 `models/MiniCPM-o-5_5-gguf/`。仓库不含权重。

在仓库根目录的 WSL2 Bash 内执行。需要 CUDA Toolkit、CMake、Ninja、GCC、curl、tar、patch。首次下载上游源码需要联网。

```bash
nvidia-smi
python3 verify_model.py models/MiniCPM-o-5_5-gguf --sha256
bash build-engine.sh --fetch
bash build-engine.sh --check
bash build-engine.sh
bash inference.sh --check
bash inference.sh
```

最后一行会在当前终端前台运行服务。已有引擎源码时跳过 --fetch。环境变量和两个 C++ 改动文件见 [引擎说明](patches/README.md)。如果权重另有目录，在 WSL 设置 EIKO_MODEL_DIR 指向包含主 GGUF 的目录。模型启动前用 nvidia-smi 确认设备顺序，需要时用 EIKO_GPU_ORDER 调整 CUDA_VISIBLE_DEVICES。

### 2. Windows 端

已测 Python 3.10、.NET 10 SDK、Windows .NET Framework 编译器和 Node.js。可选的网页工具使用本机 Chrome。首选使用兼容的已有 Python 环境。下面的安装命令只需在缺少依赖时运行。requirements.txt 记录的是这台开发机的直接依赖版本。

```powershell
$env:EIKO_PYTHON = (Get-Command python.exe).Source
$env:EIKO_DISTRO = 'SML-Omni'
& $env:EIKO_PYTHON -m pip install -r requirements.txt
.\build_private_uia.ps1
dotnet publish .\client\EIKO.csproj -c Release
.\client\bin\desktop\EIKO.Native.exe
```

EIKO_DISTRO 填自己的 WSL2 发行版名称。客户端会检测本地服务，模型已经启动时可直接复用。也可以用 `start.cmd` 打开浏览器客户端。不要同时建立两路通话，同一个推理引擎一次只接收一个会话。

### 3. 排障与测试

```powershell
Invoke-RestMethod http://127.0.0.1:19095/health
Invoke-RestMethod http://127.0.0.1:19095/live
Invoke-RestMethod http://127.0.0.1:8797/resources
python -B -m unittest discover
python benchmarks/recompute.py
```

首次建立会话时加载模型可能耗时数分钟。检查 engine.log 中的设备记录以及 performance.log 中的单元计时。服务异常时先检查进程与端口，避免重复加载。使用自己的回放数据时参考 [架构与采集说明](docs/architecture.md)。

## 前台和后台

| 说法 | 工具 | 实际效果 |
|---|---|---|
| 打开 QQ、显示 QQ、切到 QQ | `open_app` | 优先恢复已有窗口，找不到时按已安装程序的准确名称启动并尝试激活。系统不转交焦点时只提高普通窗口层级，并反馈实况。 |
| 看看 QQ、后台查看某个窗口 | `inspect_window` | 连接已有窗口，不改变层级或输入焦点。 |
| 看我当前页面 | `inspect_window` 的目标填“当前窗口” | 跟随当前可读取的前台页面。 |

不模拟鼠标或键盘，不把普通窗口永久设为置顶。后台查看不会启动程序。只驻留托盘且不支持唤醒的应用可能无法显示。Windows 可能拒绝激活请求，见 [SetForegroundWindow 文档](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-setforegroundwindow)。

## 系统工具

| 用法 | 行为 |
|---|---|
| 现在几点、今天星期几 | get_local_time 在网关进程内即时读取 Windows 日期、本地时区与时间。独立于桌面操作锁，非模型推算。 |
| 打开开始菜单 | open_start_menu 请求系统显示，再通过 IAppVisibility 核对。 |
| 查找或打开 VS Code | find_apps 同时搜索窗口和已安装目录。open_app 只启动准确匹配且通过验证的本机 GUI 应用，不接受命令行。 |
| 最大化、还原或最小化 | window_state 以进程和句柄复核状态。 |
| 打开设置或资源管理器 | 预定义 Windows 设置页或资源管理器定位，不接受任意协议。 |
| 列出、查找、读取文本、复制、改名、新建目录 | 目录浏览限定本机。执行前核对目标，不覆盖已有文件。 |
| 查设备、读音量、按百分比调节、静音 | 使用默认播放端点。语音输入与系统输出静音独立。 |

本机网关运行时只会使用启动时导入的源码。更新时可在仓库根目录运行 PowerShell 脚本 `client\UpdateGatewayWhenIdle.ps1 -GatewayId <旧网关PID> -CheckOnly` 核查。去掉 -CheckOnly 后等待通话结束，核对所有者及端口，再切换网关。停止当前任务不等于结束通话。

## 使用边界

- 原生客户端进入对话后默认跟随可读取的前台窗口。右键可停止观察。指定窗口后只跟踪该目标。UI 自动化不能识别所有自绘敏感区域，处理隐私内容前先关闭观察。
- 只在自己授权的环境使用。模型可能识别错误或在没有证据时给出错误结论。操作回执应以应用实际状态为准。桌面操作建议先用非关键数据。
- [会话日志](docs/session_journal.md) 保存在本机，文字和操作日志可能包含敏感信息。原声默认关闭。仓库不包含真实用户的录音、聊天截图、私人日志、模型文件或 WSL 磁盘。
- 上游 [llama.cpp-omni](https://github.com/tc-mb/llama.cpp-omni) 与控件映射代码保留各自的 [引擎许可](patches/LICENSE.llama.cpp-omni) 和 [OpenSkydive 许可](skydive/LICENSE)。模型由其发布方单独许可。

## 一起启动

运行原生助手时，网关会同时检查本地知识库服务并在缺失时使用研究项目原有虚拟环境启动它。已有进程直接复用。助手、研究地图和本地对话分别使用本机 8797、8796/map 和 8796/。双卡引擎使用 19095。资料库查询无需另开阅读器，不会额外加载第二个聊天模型。

正式回归在 tests，测量样本和结果在 benchmarks/local，构建日志在 logs/build。一次性脚本、截图和语音测试输出不保留。
