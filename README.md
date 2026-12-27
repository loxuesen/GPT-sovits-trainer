# GPT-SoVITS 角色训练流水线

**简体中文** | [English](#english)

> 把 GPT-SoVITS WebUI 里需要手工点四次的训练流程，变成一个可排队的本地桌面应用。
>
> A local Windows desktop app that turns the four manual training steps in the GPT-SoVITS WebUI
> into a queueable, unattended pipeline.

![主界面](docs/main-asr.png)

一个 C# WPF (.NET 8) 本地桌面应用。它不修改 GPT-SoVITS 任何文件，而是用整合包自带的 `runtime\python.exe`
直接驱动底层脚本，产出的模型与手工操作 WebUI 完全一致。

---

## 中文

### 覆盖的流程

严格按顺序执行，前一个阶段成功后才会进入下一个：

| 阶段 | 对应 WebUI | 实际执行的脚本 |
| --- | --- | --- |
| 语音识别 | 0c 语音识别工具 | `tools/asr/fasterwhisper_asr.py` 或 `funasr_asr.py` |
| 1A 训练集格式化 | 1Aabc 一键三连 | `1-get-text.py` → `2-get-hubert-wav32k.py` → `2-get-sv.py`（v2Pro 系列）→ `3-get-semantic.py` |
| SoVITS 训练 | 1Ba | `s2_train.py`（v1/v2/v2Pro/v2ProPlus）或 `s2_train_v3_lora.py`（v3/v4） |
| GPT 训练 | 1Bb | `s1_train.py` |

### 前置条件

- Windows 10 及以上
- 一个完整的 GPT-SoVITS 整合包（内置 `runtime\python.exe` 的那种），例如 `GPT-SoVITS-v2pro-20250604`
- .NET 8 SDK（只在自行编译时需要）

### 构建与运行

开发时直接跑：

```powershell
dotnet build
.\bin\Debug\net8.0-windows\GSVTrainer.exe
```

### 打包发布

```powershell
.\build.ps1                          # 自包含版，目标机器什么都不用装
.\build.ps1 -Mode framework          # 精简版，目标机器需要 .NET 8 桌面运行时
.\build.ps1 -Mode selfcontained -NoZip
```

产出在 `.\dist\` 下，同时给出目录和一个同名 zip：

| 模式 | exe | zip | 目标机器要求 |
| --- | --- | --- | --- |
| `selfcontained`（默认） | 约 64 MB | 约 59 MB | **什么都不用装**，双击即用 |
| `framework` | 约 2.8 MB | 约 1.2 MB | 需要 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0) |

发给别人用 `selfcontained`；自己机器上已经装了 .NET 就用 `framework`。

脚本里有两条哨兵，防止打包参数写错时把不该有的东西打进去或漏掉：
框架依赖版超过 20 MB、自包含版低于 20 MB、或者输出目录里除 exe 外还有别的文件，都会直接报错而不是默默产出一个坏包。

> **踩过的坑**：`dotnet publish` 的 `--self-contained false` 开关在配合 `-r` 时不生效，运行时会被一并打进「框架依赖版」（实测 134 MB）。
> 必须写成 MSBuild 属性 `-p:SelfContained=false`。脚本用的就是后者。
>
> 另外 WPF 带 5 个原生 DLL（`wpfgfx_cor3`、`PresentationNative_cor3` 等），不加
> `-p:IncludeNativeLibrariesForSelfExtract=true` 它们会散落在 exe 外面，就不是单文件了。

### 首次启动

1. 程序先找上次记录的安装目录；找不到就扫描所有固定磁盘，找名字里带 `sovits` 的目录并逐个校验。
2. 校验要求目录里同时存在 `webui.py`、`config.py`、`runtime\python.exe`、`GPT_SoVITS\s2_train.py`、`GPT_SoVITS\s1_train.py`、`GPT_SoVITS\prepare_datasets\` 下的四个脚本、`tools\asr\fasterwhisper_asr.py`。
3. **没通过校验就不会进入主界面。** 可以点「手动选择目录…」自己指定，或直接退出。

   ![没找到 GPT-SoVITS](docs/setup-empty.png)

4. 选定后会记住，下次直接进主界面。

### 显卡检测

启动后自动检测，用的是 GPT-SoVITS 自己的 `config.py`：

- `config.py` 用 PyTorch 枚举设备，会排除显存不足 4GB、算力低于 5.3 的设备。**核显没有 CUDA 能力，不会出现在结果里。**
- 检测到的独立显卡**全部自动选中**（多张卡时 GPU 卡号自动填成 `0-1` 这样的形式）。
- PyTorch 探测失败时退回 `nvidia-smi`，它同样只列出 NVIDIA 独立显卡。
- 显卡集合发生变化（含首次运行）时，会按显存容量套用 WebUI 的默认批大小；显卡没变则保留你调好的值。

卡号格式 `0-1` 在四个阶段里都成立：1A 按 `-` 拆成多进程（每卡一个），两个训练脚本内部会把它转成 `CUDA_VISIBLE_DEVICES`。

### 任务队列

「角色名 + 语音片段目录 → 加入队列」，参数以加入那一刻的取值为准存进任务，之后改面板不会影响已排队的任务。

- 队列严格按顺序执行，一个角色的四个阶段全部完成后才自动开始下一个。
- 选中队列任务后点「参数应用到选中」会用当前面板的值覆盖它；成功后在按钮下方显示
  「当前设置已应用到选中任务「角色名」」，4 秒后自动收起。
- 已成功的任务会被跳过，方便中途停止后继续。
- 单个任务失败时，默认继续下一个；勾选「失败后暂停队列」则整队停下。该开关在每个任务的参数快照里。
- 每个任务的完整日志写在 `%APPDATA%\GSVTrainer\logs\`。
- **队列执行期间参数面板与队列编辑按钮会置灰**：队列在启动时对任务列表取快照，运行中改参数或增删任务都不会影响本次执行，锁掉可以避免误以为改动生效了。
- **保存频率大于总轮数时会自动收窄**并在开始前提示。两个训练脚本都按 `(epoch + 1) % save_every == 0` 决定是否保存，保存频率大于总轮数时这个条件永不成立，训练跑完了却一个模型都不会写。原版 WebUI 也有这个坑。

### GPT 权重保存在哪

和原版 WebUI 一致：GPT 的小模型写到 `<安装目录>\GPT_weights_<版本>\<实验名>-e<轮次>.ckpt`
（v2ProPlus 就是 `GPT_weights_v2ProPlus`）。程序把 `half_weights_save_dir` 显式设成这个绝对目录，
训练前建好它，GPT 进程退出后核对默认目录里确实出现了新权重，并把完整路径写进任务日志。

如果进程正常退出却没有产出文件（例如关掉了「在每次保存时间点将最终小模型保存至 weights 文件夹」），
任务不会静默显示「已完成」：勾了小模型导出却找不到文件会直接报错并给出期望路径。
保存频率大于总轮数时仍会先收窄到总轮数（见上），保证最后一轮一定落盘。`--selftest` 会打印六个版本的默认目录。

### 实验名冲突

加入队列时如果 `logs` 下已经有同名的实验目录，会弹出窗口列出这几件事再让你决定：

![实验名冲突](docs/conflict.png)

- 目录路径、创建时间、最近一次活动（含目录内所有文件与标注文件的时间）
- **来源**：有 `gsvtrainer.experiment.json` 标记就是本流水线创建的，否则算外部实验
- 标注文件是否可用（`output\asr_opt\<语音目录名>.list` 里有几条第几段式）
- 权重目录下是否已有同名模型
- 已经存在的训练中间产物

两个选项：

| 选项 | 行为 |
| --- | --- |
| **复用现有数据** | 跳过语音识别直接用现有 `.list` 跑一键三连；已经算好的特征按「跳过已完成的分步」自动复用。标注不可用时会退化成重新识别 |
| **清空重建** | 删除整个实验目录与它在 `output\asr_opt` 下的同名 `.list`，从头执行。**不会删除权重目录里已训好的模型** |

**默认建议哪个**由「距今 N 天以内算最近实验」决定（在训练队列面板里，默认 7 天）：
`标注可用 且（本流水线创建 或 在 N 天以内）` → 建议复用；否则建议清空重建。建议只是默认焦点，最终由你选。

标记文件放在实验目录里是安全的：GPT-SoVITS 的脚本不会枚举这个目录（`s1_train.py` 的 `listdir` 只作用于 ckpt 子目录，`utils.py` 用的是带正则的 glob），而且该目录本来就混有 `config.json`、`train.log`、tensorboard 事件等文件。

### 顶栏的快捷入口

| 按钮 | 作用 |
| --- | --- |
| 打开 WebUI | 启动 GPT-SoVITS 自带的 `go-webui.bat`。**不要与训练队列同时跑**，两者都会用到 `TEMP` 目录 |
| 导入模型 | 从压缩包或单个文件导入权重，见下 |
| 重新检测显卡 / 打开安装目录 / 更换安装目录 | 见上文「显卡检测」与「首次启动」 |

#### 导入模型

![导入模型](docs/import.png)

两种入口：**选压缩包**（`.zip` / `.7z` / `.rar` / `.tar` / `.tar.gz`）或**单独指定** `.ckpt` / `.pth`。
压缩包用 [SharpCompress](https://github.com/adamhathcock/sharpcompress) 解，不依赖机器上装没装 7-Zip。

解开后自动判定每一项：

- **类型**看扩展名：`.ckpt` → GPT，`.pth` → SoVITS
- **模型名**取文件名（也就是导入后显示在 WebUI 模型列表里的名字）
- **版本**先按压缩包内的相对路径推测（`SoVITS_weights_v2ProPlus`、`gsv-v2final-pretrained` 这类目录名都带版本字样），
  推不出来的用当前选中的版本。列表里每一项都能单独改版本

如果路径线索不可靠，可以点「读文件内容认版本（较慢）」——它会真正打开每个勾选的文件读取里面记录的版本
（SoVITS 读 `config.model.version`，GPT 读 `config.train.half_weights_save_dir` 反推），代价是每个文件十几秒。

目标位置已有同名文件会先汇总确认一次再覆盖。解压用的是临时目录，关闭窗口时清掉。

> 解压逐条校验目标路径，挡掉 zip-slip（条目名形如 `../../x` 或绝对路径）。压缩包来自外部，这一步不能省——
> `--archive "压缩包"` 这个命令可以用来单独验证某个包能否正确解析。

### 参数

参数面板的每一项都对应 WebUI 上的一个控件：

| 面板 | 说明 |
| --- | --- |
| 训练模型版本 | v1 / v2 / v3 / v4 / v2Pro / v2ProPlus，联动预训练权重、权重输出目录、训练脚本与配置文件 |
| GPU 卡号 | 自动填入，可手改 |
| 语音识别 | ASR 模型、模型尺寸、语言、精度、标注输出目录 |
| 1A 训练集格式化 | BERT 路径、SSL 路径、SoVITS-s2 路径、是否跳过已完成的分步 |
| SoVITS 训练 | batch_size、total_epoch、文本模块学习率、save_every_epoch、仅存最新权重、导出小模型、梯度检查点、LoRA 秩 |
| GPT 训练 | batch_size、total_epoch、save_every_epoch、仅存最新权重、导出小模型、DPO |

![SoVITS 训练](docs/main-sovits.png)

#### 训练参数的取值范围

滑块的范围与步长逐项照搬 `webui.py` 里同名 `gr.Slider` 的参数（本机那份与 GitHub main 的 SHA256 完全一致）。
切换版本或换了显卡后，越界的取值会被自动收回区间内。

| 控件 | 范围 | 步长 | 备注 |
| --- | --- | --- | --- |
| SoVITS batch_size | 1 ~ 默认值×3 | 1 | 默认值由显存推出，8GB 卡为 4，故上限 12 |
| SoVITS total_epoch | 1 ~ 25（v3/v4 为 16） | 1 | |
| SoVITS 文本模块学习率 | 0.2 ~ 0.6 | 0.05 | **仅 v1/v2/v2Pro/v2ProPlus 显示** |
| SoVITS save_every_epoch | 1 ~ 25（v3/v4 为 10） | 1 | |
| SoVITS LoRA 秩 | 16 / 32 / 64 / 128 | — | **仅 v3/v4 显示**，四选一 |
| SoVITS 梯度检查点 | — | — | **仅 v3/v4 可用**，其余版本恒为关 |
| GPT batch_size | 1 ~ 40 | 1 | |
| GPT total_epoch | 2 ~ 50 | 1 | |
| GPT save_every_epoch | 1 ~ 50 | 1 | |

默认批大小沿用原版 `set_default()` 的口径：显存按「GiB + 0.4」估算，非 v3/v4 取一半，v3/v4 取八分之一。
半精度不可用时（老显卡），程序会自动把 `fp16_run` 关掉并把批大小减半，与 WebUI 的行为一致。

#### 语音识别的选项

下拉项显示中文说明，实际传给脚本的仍是原始参数值——选「自动识别」传的是 `auto`，选「float32（最准）」传的是 `float32`。

| 选项 | 候选 |
| --- | --- |
| ASR 模型 | Faster Whisper（多语种，推荐）、达摩 ASR（中文 / 粤语） |
| ASR 模型尺寸 | medium（中等）、medium.en（仅英文）、large-v2（大）、large-v3（最大，最慢）、large-v3-turbo（推荐，快且准） |
| ASR 语言设置 | 自动识别 / 中文 / 粤语 / 英文 / 日文 / 韩文 |
| 数据类型精度 | int8（最快，省显存）、float16（平衡）、**float32（最准，默认）** |

切到「达摩 ASR」后尺寸只剩 `large`、语言只剩中文与粤语、精度只剩 `float32`；
原本选中的取值若在该后端不合法，会自动回落到它的第一个候选。

### 自检命令

不打开界面就能验证环境是否可用：

```powershell
.\GSVTrainer.exe --selftest  报告.txt   # 安装检测、显卡检测、六版本配置渲染、编码混流、保存频率
.\GSVTrainer.exe --asr "音频目录"        # 只跑语音识别阶段，确认 ASR 在本机是否可用
.\GSVTrainer.exe --archive "压缩包"      # 只解压并列出认出来的模型，验证压缩包能否正确导入
.\GSVTrainer.exe --smoke     报告.txt   # 临时造音频真跑一遍 1A 阶段
.\GSVTrainer.exe --smoke-all 报告.txt   # 再跑 SoVITS 与 GPT 各一轮，验证权重能落盘
.\GSVTrainer.exe --screenshot 界面.png  # 把主界面离屏渲染成 PNG，不弹出窗口
```

截图模式还有几个变体，用于核对不常出现的界面：`--screenshot-dropdown`（展开所有下拉框）、
`--screenshot-locked`（队列执行中的参数锁定态）、`--screenshot-import`（导入模型窗口）、
`--screenshot-conflict`（用真实的最近实验目录构造冲突窗口）、`--screenshot-tooltip`（提示气泡）、
`--screenshot-setup`（定位窗口的扫描中 / 扫到候选 / 一个都没扫到三种状态）。

`--smoke` 与 `--smoke-all` 跑完会清理实验目录、临时音频和产出的权重。
`--screenshot` 会等显卡探测结束后截图，并把每个参数标签页单独渲染成 `界面.tabN.png`。

> 路径含空格时，PowerShell 的 `Start-Process -ArgumentList` 数组不会自动加引号，请写成
> `-ArgumentList "--selftest `"$out`""`，或直接调用 `& .\GSVTrainer.exe --selftest "$out"`。

### 与 WebUI 的关系

- 子进程的工作目录是安装根目录，因为训练配置里的 `logs/<实验名>` 都是相对它解析的。
- 会自动维护 `<root>\runtime\Lib\site-packages\users.pth`，内容与内容不符时会重写。整合包的 `python39._pth` 启用了 `import site`，脚本又用 `-s` 启动，这个文件是子进程找到 `tools` 与 `GPT_SoVITS` 的唯一途径。
- 给子进程加了 `PYTHONUTF8=1` 与 `PYTHONUNBUFFERED=1`，否则中文日志会乱码、输出会卡在缓冲区里看不到。
- 训练配置写到 `<root>\TEMP\gsvtrainer_s2.json` 与 `gsvtrainer_s1.yaml`，不会覆盖 WebUI 的 `tmp_s2.json` / `tmp_s1.yaml`。

### 两个已知的环境问题

这两个都不是本程序引入的，但只有本程序会把它暴露出来。

#### ASR 的退出码

faster-whisper 在转写全部完成、标注文件也已写盘之后，会在解释器收尾阶段以
`-1073740791 / 0xC0000409`（`STATUS_STACK_BUFFER_OVERRUN`）结束。已确认：

- 与精度无关，`int8` / `float16` / `float32` 都一样；
- 与程序加的环境变量无关，去掉 `PYTHONUTF8` 等变量后手工调用同样复现；
- 标注文件每次都完整生成。

WebUI 的 `open_asr` 从不检查退出码，所以从来看不到这个现象。本程序**以标注文件是否可用作为判据**，
退出码只作为提示写进日志；只有标注文件缺失或格式不完整时才判失败。1A 与训练脚本退出码正常，仍按退出码判失败。

#### 日志里的两种编码

同一个子进程会混用两种编码输出：

- **Python 层**按 `PYTHONIOENCODING=utf-8` 输出 UTF-8；
- **PyTorch、c10d 这类原生库**绕过 Python 的文本编码，直接经 C 运行时的 ANSI 代码页写出，中文落在 GBK 上。

只按 UTF-8 解码会让后者变成一片 `�`。程序改为**逐行先试严格 UTF-8，失败再按系统 ANSI 代码页解**，
两种都能正确还原。`--selftest` 里的 `[编码]` 一节会实际跑一遍这个混流场景来验证。

### 界面配色说明

`App.xaml` 里 TextBox、ComboBox、ComboBoxItem、Slider、ScrollBar、DataGridCell、ToolTip **都带了完整的 `ControlTemplate`**。
这不是多余：WPF 的 Aero2 主题默认模板不跟随 `Background` / `Foreground` 属性，只设属性会得到系统默认的浅色外观，
在深色界面上表现为白底浅字、或者干脆一片白。改动配色时请一并改模板里的触发器，不要退回只设属性的写法。

已经因为这条规则踩过的坑（症状 → 根因）：

| 症状 | 根因 |
| --- | --- |
| 输入框白底浅字看不清 | TextBox / ComboBox 未重写模板 |
| 面板里一条刺眼白条 | ScrollBar 未重写模板 |
| 队列选中行没有高亮 | DataGridCell 模板把 `Background` 写死成 `Transparent`，且缺 `IsSelected` 触发器 |
| 鼠标悬停提示一片空白 | ToolTip 未重写模板，全局 TextBlock 隐式样式的浅色字压在浅色底上 |

还有一条相邻的坑：**全局 `TextBlock` 隐式样式的 setter 优先于继承值**。想在某块区域内改文字颜色，
把样式放进就近的 `Resources` 是**不够**的——`ContentPresenter` 生成文本时不会用上它。
可靠做法是在模板里直接声明 `TextBlock` 并写死属性（局部值优先级最高），ToolTip 就是这么处理的。

`Controls/SliderField` 的滑块**刻意不挂任何绑定**，取值全部由代码单向写入。双向绑定会在激活期间（此时 `Minimum` 与 `Maximum` 尚未解析完）把滑块自带的钳制结果回写给模型，静默改坏用户参数——这个坑也已经踩过一次。

### 代码结构

```
Models/     GsvVersion 版本目录、GsvInstallation 安装校验、PipelineSettings 参数与取值范围、
            TrainingTask 任务、AppState 持久化状态、ImportCandidate 导入候选
Services/   GsvLocator 目录发现、GpuDetector 显卡探测、GsvEnvironment 环境与 users.pth、
            GsvPipeline 四个阶段、YamlLite 训练配置改写、QueueRunner 队列、ProcessRunner 进程、
            ArchiveExtractor 解压、ModelInspector 版本识别、ExperimentProbe 实验目录检查、
            SettingsStore 状态存储、SelfTest / SmokeTest / UiSnapshot 自检与截图
Controls/   SliderField 滑块加数值输入框
SetupWindow / MainWindow / ImportModelWindow / ExperimentConflictWindow
```

---

## English

**English** | [简体中文](#gpt-sovits-角色训练流水线)

### What it is

A local Windows desktop app (C# WPF, .NET 8) that automates character voice model training in
[GPT-SoVITS](https://github.com/RVC-Boss/GPT-SoVITS).

GPT-SoVITS ships a Gradio WebUI where you click through four steps by hand for every character.
This app turns that into a queue: define your characters once, press start, and it walks
speech recognition → dataset formatting → SoVITS training → GPT training for each one, in order
and unattended.

It never modifies GPT-SoVITS. It drives the bundled `runtime\python.exe` with the same command
lines and environment variables the WebUI uses, so the models it produces are identical to
training by hand.

### Features

- **Finds GPT-SoVITS on first launch.** Scans every fixed drive, validates 11 marker files, and
  refuses to open the main window until a real install is chosen.
- **Selects your discrete GPU automatically.** Asks GPT-SoVITS's own `config.py`, so integrated
  graphics never appear and multi-GPU machines get every card selected.
- **Exposes every training parameter** with the same ranges and steps as the original sliders.
- **Task queue.** Characters run one after another; a finished task starts the next automatically.
- **Apply settings to a selected task** from the panel; a confirmation ("当前设置已应用到选中任务「…」")
  appears under the buttons and hides after four seconds.
- **GPT weights land in WebUI's default directory** (`<install>\GPT_weights_<version>`). The app sets the
  same absolute `half_weights_save_dir`, creates it before training, then verifies the exported
  `<experiment>-e<epoch>.ckpt` exists and logs its full path. A claimed export with no file fails loudly.
- **Parameters lock while a queue runs**, so an in-flight job cannot be edited by accident.
- **Experiment name conflicts** are surfaced with the folder's age, whether this app created it,
  and what it already contains — then you choose to reuse the dataset or rebuild from scratch.
- **Model import** from loose `.ckpt` / `.pth` files or a `.zip` / `.7z` / `.rar` archive, with
  type, name and version detected automatically.
- **Encoding handled correctly.** PyTorch and c10d write through the Windows ANSI code page while
  Python writes UTF-8; the log reader falls back per line so nothing degrades into `�`.

### Requirements

- Windows 10 or later
- A complete GPT-SoVITS integrated package (the kind that ships `runtime\python.exe`)
- .NET 8 SDK — only if you build from source

### Build

```powershell
dotnet build
.\bin\Debug\net8.0-windows\GSVTrainer.exe
```

### Package for distribution

```powershell
.\build.ps1                    # self-contained, ~64 MB, nothing to install on the target machine
.\build.ps1 -Mode framework    # ~2.8 MB, needs the .NET 8 Desktop Runtime
```

Both land in `.\dist\` as a folder and a matching zip. The script refuses to produce a package
whose size or contents do not match the requested mode.

### Diagnostics

```powershell
.\GSVTrainer.exe --selftest  report.txt   # install + GPU detection, config rendering, encoding, save frequency
.\GSVTrainer.exe --asr "dir"              # run only the speech recognition stage
.\GSVTrainer.exe --archive "file.7z"      # extract an archive and list the models it recognises
.\GSVTrainer.exe --smoke     report.txt   # synthetic dataset through the dataset formatting stage
.\GSVTrainer.exe --smoke-all report.txt   # ... plus one epoch each of SoVITS and GPT training
.\GSVTrainer.exe --screenshot ui.png      # render the UI offscreen without opening a window
```

### License

[MIT](LICENSE)
