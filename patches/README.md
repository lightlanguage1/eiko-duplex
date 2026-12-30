# 双卡全双工引擎

本目录保留 [tc-mb/llama.cpp-omni 固定版本](https://github.com/tc-mb/llama.cpp-omni/tree/3bc9f6e560cb722d3992bd42b574cd5b5dadeda6) 的本地改动。根目录 engine.commit 指定上游提交。对照 GitHub 该提交的完整文件树，共核对 3,913 个文件，除下列两个 C++ 文件外未发现其他内容差异。上游许可见 LICENSE.llama.cpp-omni，其他库仍遵循各自的许可。

## 复现步骤

在仓库根目录的 Linux / WSL2 Bash 执行。需要 curl、tar、GNU patch、sha256sum、CMake、Ninja、GCC/G++ 和支持对应显卡的 CUDA Toolkit。实际构建缓存显示 Ubuntu 24.04、GCC 13.3、CUDA 12.8.93。当前机器为裁剪过的运行环境，复现机须自行安装构建依赖。

```bash
# 只在首次且不存在 engine 目录时下载固定上游源码并应用补丁
bash build-engine.sh --fetch
bash build-engine.sh --check
# 已准备好源码后可离线编译
EIKO_BUILD_JOBS=4 bash build-engine.sh
```

默认生成 build/bin/llama-omni-server。若要复现原有 /opt/build 目录，可设 EIKO_BUILD_DIR=/opt/build。避免覆盖正在运行的构建。源码使用 LF。脚本检查两份 C++ 文件的 SHA-256，遇到未知版本时拒绝覆盖。已有固定版本的干净 engine 目录可以直接执行构建命令，脚本会先应用补丁。--check 仅检查补丁后的两文件，不启动服务。验证记录包括 Bash 语法、补丁反向 dry-run 与本机两文件哈希，未重新全量编译。

## 实际改动

| 位置 | 改动 | 观测或限制 |
|---|---|---|
| tools/omni/omni.cpp | 图像帧共享位置，音频补齐按实际 KV 格数计算。工具模式达到 7/8 容量或超过单元上限时尝试滚动 | 保留画布与缓存一致性检查，日志检索 KV_SURGERY DONE、MISMATCH 及 kv_surgery: canvas track |
| tools/omni/omni.cpp | SML_TTS_GPU=0 或 1 时，TTS 自回归模型独占一个逻辑设备，不沿用语言模型的分层比例 | 启动日志检索 SML speech model。这里只设设备位置，显存仍与其他模块共享 |
| tools/server/ws_handler.cpp | SML_TOKEN2WAV_DEVICE 指定声码转换设备，例如 cuda:1 | 未设置时沿用上游 gpu:0。检索 SML Token2Wav device |
| tools/server/ws_handler.cpp | omni 语音块允许附带零或一帧画面 | 允许关闭视频后继续通话。多帧仍拒绝，上游报错文本仍写 exactly 1 |
| tools/omni/omni.cpp | SML_TIMINGS 环境变量存在时在相应解码路径输出 SML_FRAME | content 排除控制和用户定义 token。decode_ms 不含采集、传输和音频播放，工具调用模式请另看网关 response.unit.metrics |

设备编号取决于 CUDA_VISIBLE_DEVICES 的可见顺序，启动前检查 nvidia-smi。默认编译 SM 75 和 86，分别对应 RTX 2080 Ti 和 RTX 3080。GGML_CUDA_NO_PEER_COPY=ON 与 GGML_CUDA_NCCL=OFF 来自实机 CMakeCache。语言模型的 --tensor-split 55,45 表示相对分层权重，无法据此直接推算总显存占比。视觉与音频分别使用上游已有的 Omni_BACKEND_DEVICE 与 MTMD_BACKEND_DEVICE。需要在日志中核对最终设备，勿仅根据环境变量断定实际运行位置。
