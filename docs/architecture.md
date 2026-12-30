# 双卡运行与全双工对话

## 进程和数据方向

```mermaid
sequenceDiagram
    participant U as Windows 客户端
    participant G as Python 网关
    participant E as WSL2 引擎
    participant W as 现有应用窗口
    U->>G: /live · start
    G->>E: /backend · session.init · 全双工和工具定义
    E-->>G: session.created
    G-->>U: ready
    par 持续输入
        U->>G: PCM16 语音块
        G->>E: input.append · 浮点 PCM 和可选 JPEG
    and 异步输出
        E-->>G: 文字与音频增量
        G-->>U: 文本和 WAV 音频包
    and 操作并核对
        E-->>G: 结构化工具调用
        G->>W: 查找已有窗口、定位控件
        W-->>G: 窗口内容和可操作控件
        G->>W: 校验目标后直接执行一次
        W-->>G: 重新读取目标状态
        G->>E: input.tool_result
    end
    U->>G: 插话或停止
    G-->>U: 打断确认或取消确认
```

Windows 网关和 WSL 引擎均只监听本机。网关的 /live 是 WebSocket，模型服务的 /live 是查询活跃会话数的 HTTP 接口。模型服务 /health 成功不代表权重已热加载。设备放置应在首个实际会话建立后复核。

## 关键路径

| 路径 | 实现 |
|---|---|
| [inference.sh](../inference.sh) | 指定可见设备、层切分、音视频设备、上下文、批量和服务器端口。 |
| [build-engine.sh](../build-engine.sh) 和 [补丁](../patches/dual-gpu.patch) | 根据 engine.commit 重建修改过的 C++ 代码，分别控制自回归 TTS 与 Token2Wav。 |
| [NativeAudio.cs](../client/NativeAudio.cs) | WinMM 采集、语音活动检测、播放和本地打断。每个采集块 20 ms，将 50 个块合并成 1 秒。 |
| [NativeSession.cs](../client/NativeSession.cs) | 独立收发循环，有界发送队列和取消代次，避免取消后继续提交旧输入。 |
| [CallController.cs](../client/CallController.cs) | 录音、播报、草稿、任务进度、停止与恢复。 |
| [gateway.py](../gateway.py) | 同一连接并行接收媒体、转发回答和协调工具调用。 |
| [omni_client.py](../omni_client.py) | 将 32,000 字节单声道 PCM16 转成 16,000 个浮点采样，处理引擎事件和工具编号。 |
| [actions.py](../actions.py) | 合并观察画面与输入，保存任务目标、修订号、操作记录和回执。 |
| [attached_window.py](../attached_window.py) 与 [app_pool.py](../app_pool.py) | 发现已有窗口，按进程和窗口句柄分别管理。解除连接不终止用户的应用。 |
| [workbench.py](../workbench.py)、[uia_binding.py](../uia_binding.py) | 根据真实控件名、所属窗口和父级重定位。发送后再检查同一控件的状态。 |
| [session_journal.py](../session_journal.py) | 异步写本地日志，不把原图写进会话日志。 |
| [网页客户端](../ui/index.html) | 可选的本机浏览器入口，功能和原生客户端存在差异。 |

## 双卡验证

原设备日志确认了下列后端，已去掉时间、路径和进程信息。

```text
vision_weights: vision weights using CUDA0 backend
SML speech model CUDA0
audition_ctx: CLIP using CUDA1 backend
Token2Wav: vocoder using cuda:1
```

主干使用 Q4_K_M，音频、视觉、TTS、投影器以及声码转换组件单独加载。默认上下文 262,144，batch 1,024，microbatch 256，CPU 线程 6。启动时禁止 mmap。修改卡序后，CUDA0 和 CUDA1 代表重新映射的逻辑编号。

## 实时性与失败边界

本地打断会先清播放缓冲，再通知网关。静音、打断播报和取消任务是三件事。已经交付到外部软件的鼠标消息不保证能回滚。模型输入以 1 秒为单位，每个单元最多一张 JPEG，模型看到的帧数可能少于后台采集数。任务或窗口切换时丢弃过期画面。

系统会区分控件发生变化和操作目标完成。找不到目标、重名歧义、父级改变或原窗口关闭时需要重新观察。桌面控件树有深度、节点数和摘要长度限制。浏览器未显示的后台标签页、缩到托盘的应用、未暴露控件的自绘页面均可能无法判断。

## 自己采集

请在没有其他通话时执行。在 benchmarks/local/inputs 下准备一段 16 kHz 单声道 16 位 PCM 的 voice.wav。图文回放还需 screen.wav 与 sample.jpg，保持同一张静态图。录音只用普通问答，避免触发有副作用的工具。回放脚本会在 benchmarks/local/results 写入计时结果。仅在明确要求保留音频时使用 --keep-audio。

```powershell
# 第一个终端
python monitor.py 120
# 第二个终端，依次运行
python measure.py voice
python measure.py screen
python benchmarks/recompute.py
```

monitor.py 追加至 benchmarks/local/results/resources.csv。最后一条命令默认复算已提交的历史 CSV。要导出自己的测量结果，参看 [数据说明](../benchmarks/README.md)。记录首音时应同时保留会话准备时间、输入长度、音频包首次到达时间和播放缓冲，避免把冷启动混进对话延迟。

## 双卡长通话与复用

旧实测在 16,384 格、6:4 分层下运行。一次断开前已用 15,837 格，新输入 84 格，加上 512 格生成预留共需 16,433 格。视觉帧可能共享位置，不能把 n_past 当作实际 KV 占用。

新启动默认 262,144 格、55:45 分层。按 10 层全注意力、2 个 KV 头、每头 K/V 各 256 维和 FP16 估算，每格 20 KiB，两卡共 5 GiB，未计循环状态、计算缓存与语音视觉组件。可在 WSL 里用 EIKO_CONTEXT=131072 bash inference.sh --check 检查小一档配置，启动时保留变量并去掉 --check。检查不加载权重。

- 同一通话持续复用原生 KV。工具模式在 session.init 的 config 里请求 kv_surgery，每 256 格预算一个媒体单元，默认超过 1,024 个单元或实际占用达到 229,376 格开始尝试滚动（至少保留一个单元），文本起始保留配置为 1,024，滑窗为 8,192。普通模式沿用 capacity。媒体单元长度不固定，不能保证降到上限以下。实测需检查 engine.log 的 KV_SURGERY DONE 和一致性。
- 相同来源、字节完全一致的连续画面最多每 12 秒刷新一次。新画面、操作返回画面立即通过。相同只读工具仍实际执行，仅对 8 秒内完全相同的连续长回执返回简短确认。通话日志 context_reuse 中 frames 和 count 分别记录省下的画面及长回执次数。
- 新会话不继承聊天、截图或工具结果。当前运行进程不能在线扩容。升级脚本默认只换网关，显式指定 EngineId 后还会校验本项目引擎身份，等待两端均空闲才切换。

### 图像和语音交替回归

测试会话单独把 context_max_units 设为 4，text_sink 设为 4，text_sliding_window 设为 16，保持主干 262,144 格与 45 项工具声明。24 个一秒静音单元，每 7 个单元强制发送一次相同灰色 JPEG，其余 20 张由网关策略去重。未执行模型产生的工具请求。

修复前的短测中一帧使用 82 格却只推进 25 个位置，图像后的音频补齐混用两个单位，出现 canvas track 4212、live cells 4268，滚动被跳过。修复后引擎日志记录 20 次 KV_SURGERY DONE，20 次一致性 OK，最后 4234 → 4208。测试中两卡整卡采样分别为 16763 和 16142 MiB。这是小窗口触发回归，尚未覆盖正常 1024 单元滚动耗时或 229376 格高水位。

### 自绘窗口输入与回读

新工具 visual_draft 接收窗口截图内的千分比坐标和单行草稿。MiniCPM 选择输入区域，OpenCV 从实际窗口中提取长方形候选以辅助定位。坐标命中唯一候选、窗口身份和目标区域通过复核后才发送局部窗口消息。新工具不调用系统鼠标、全局按键或剪贴板，不支持回车。最近八次视觉操作在同一窗口和近似坐标下核对图像，未发生变化时阻止重复点击。

Windows OCR 从标准输入读取局部 PNG，用本机识别语言回读输入前后内容。未识别到新增的完整文字时返回未核实，不自动重打。自绘窗口可能忽略 WM_CHAR，控件轮廓不能证明焦点归属，识别失败也不能证明界面没有发生写入。该工具不提供发送动作。

Qt 顶层窗口没有原生 Edit 子控件时，visual_input.local_focus 在局部点击前通知窗口获得逻辑焦点，退出时仅在它仍处于后台时通知失焦。不会调用 SetFocus、SetForegroundWindow、AttachThreadInput 或系统模拟按键。若应用原本就在前台，不发送这对通知。实际输入前再次核对前台句柄和命中区域。测试清理使用独立的窗口内退格操作，不对模型开放删除或提交按键。

### 后台检索

web_search 将用户要求查询的关键词发往 Bing RSS。保留至多五个编号结果，去重并校验关键词和型号数字；空集时自动尝试引号精确搜索一次。search_read 只能读取同一通电话最近一组结果中的 HTTPS 地址。正文提取优先 article，忽略脚本和导航，不运行页面脚本，不加载图片、字体及嵌入内容。站点跳转、验证页或缺少静态正文时可能无法获得有效摘录。模型收到摘要和页面摘录两种不同说明，相关性过滤不能取代来源核验。

该操作不启动 Chrome、不切换当前窗口。搜索单独排队，仍可打断或取消。若本机代理把来源域名全部解析为 198.18.0.0/15，读取正文时通过 dns.google 公共 HTTPS DNS 获取并校验实际公网 IPv4，仍以原域名校验 HTTPS 证书。搜索词会发往搜索服务，正文请求会访问所选来源。禁止把本地隐私资料拼入查询。

### 本地研究库

EIKO_RESEARCH_MAP 指向含 knowledge.py 和 library/knowledge.sqlite3 的原研究地图目录。工具调用使用已有命令行的只读 ask 与 journal 子命令，不启动推理模型、浏览器或数据库服务。knowledge_search 返回至多三个来源摘录；knowledge_page 按资料编号和页码读取片段；research_journal 按关键词筛选研究记录。保留来源编号、页码和实验限制。库未连接时报告失败，不会把本地查询转发给网页搜索。历史聊天库不参与查询。
