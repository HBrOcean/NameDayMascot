# NameDayMascot

一只住在桌面上的 Q 版桌面宠物。透明无边框、始终置顶、随意拖动，单击会播动作，支持多套皮肤切换和全局快捷键。

| | |
|---|---|
| **技术栈** | .NET 10 · Avalonia 11.3 · FluentAvalonia · spine-csharp 4.2 · SkiaSharp · SharpHook · Velopack |
| **平台** | Windows（完整功能）· macOS / Linux 可运行，窗口特效与开机自启仅 Windows 生效 |

## 下载

到 [Releases](https://github.com/HBrOcean/NameDayMascot/releases) 下载：

- **`NameDayMascot-win-Setup.exe`**：推荐。安装版，支持设置面板里的应用内更新。
- **`NameDayMascot-win-x64.zip`**：便携版，解压后双击 `NameDayMascot.exe` 即可。

两者都是自包含的，**不需要另外安装 .NET 运行时**。便携版检查到新版本时会引导到发布页手动下载。

## 特性

- 30fps 实时渲染 Spine 动画，透明背景，不占任务栏
- 启动时先播一遍入场动画，再自然转入待机
- 拖动移动、位置记忆；可以拖到屏幕外，不吸附不回弹（托盘「重置位置」一键叫回）
- 单击随机播放一个动作，播完自动回待机
- 定时随机动作：默认每 20 秒自己动一下，间隔 5~180 秒可调，可关闭
- 角色语音：默认英语，可切中/日/韩；支持点击说话、动作说话、定时自言自语
- 右键菜单：设置 / 播放动作 / 重置位置 / 隐藏 / 退出
- 皮肤自动扫描，托盘与设置面板双入口切换
- 全局快捷键播放指定动作，可自由绑定
- 单实例保护：重复启动会唤醒已有实例，不会开出第二只
- 完整的设置面板，改动即时生效

## 默认快捷键

全部为 `Ctrl + 键`，可在「设置 → 按键」里自由修改，支持 `Ctrl+Shift+A` 这类多修饰组合。

| 快捷键 | 动作 | 快捷键 | 动作 |
|---|---|---|---|
| `Ctrl + Y` | 打开设置面板 | `Ctrl + G` | giddy |
| `Ctrl + N` | 关闭设置面板 | `Ctrl + H` | hit |
| `Ctrl + 1` | skill1 | `Ctrl + I` | idle |
| `Ctrl + 2` | skill2 | `Ctrl + P` | posture |
| `Ctrl + D` | die | `Ctrl + S` | sleep |
| `Ctrl + Q` | unique | `Ctrl + B` | born |

> 全局钩子只监听、不拦截。所以在编辑器里按 `Ctrl+S` / `Ctrl+B` 会同时触发编辑器自身的功能，介意的话改成 `Ctrl+Shift+字母`。

## 皮肤

启动时扫描 `Assets/characters/` 下的每个子目录，哪个目录里凑齐了同名的 `.atlas` 和 `.skel`，就算一套可用皮肤。

内置三套（UTTU「命名日」系列），列表里排在最前：

| ID | 名称 |
|---|---|
| 311801 | 命名日 · 一 |
| 311802 | 命名日 · 二 |
| 311803 | 命名日 · 三 |

### 添加自己的皮肤

1. 在 `Assets/characters/` 下新建子目录，目录名就是皮肤 ID（例如 `my_pet`）
2. 放入同名文件：`my_pet.atlas`、`my_pet.skel`，以及 atlas 里声明的图集
3. 想要自定义显示名，在目录里放一个 `display.txt`（UTF-8，第一行即名字）
4. 打开设置 → **皮肤** → 点「刷新列表」

资源不齐的皮肤会显示成灰色并标注「资源缺失」，不会让列表变空。

设置面板里的预览图是运行时渲染出来的（图集本身是散件拼图，不能直接当缩略图）。首次渲染后缓存到配置目录，换模型后对不上时点「重建预览图」即可。

## 语音

默认**英语**，可在「设置 → 语音」里切中/日/韩，也能调音量、开定时自言自语、让点击或动作时顺带说一句。

几个细节：

- **音量即时生效**：拖滑块时正在说的那句就会跟着变，不用等下一句
- **台词气泡**：说话时角色头顶弹出台词（需目录里有同名 `.txt`，可在设置里关掉）。气泡宽度跟随窗口，缩放调小也不会被裁
- **语音分类**：技能/特殊动作说战斗台词（`fightingvoc`），定时和日常说主线台词（`mainvoc`）
- **不打断你**：拖动窗口、窗口隐藏、或正在说话时，定时语音都会让路（跳过这一轮而不是硬切断）
- **按键也能说话**：设置 → 按键 → 下拉选「(说句话)」，快捷键一按就说一句

语音文件放在：

```
Assets/characters/{角色ID}/voice/{en|zh|jp|kr}/*.ogg    ← 音频
Assets/characters/{角色ID}/voice/{en|zh|jp|kr}/*.txt    ← 台词（可选，气泡用）
```

同一角色的不同装束（如 311801 / 311802 / 311803）共用一套语音，不需要重复放。内置已带命名日的四语语音，开箱即可说话。

### 自己下载语音

```bash
# 给素材 ID，脚本会自动反查角色页
python tools/fetch_voice.py 311801

# 也可以直接给角色 slug，只下英语和中文
python tools/fetch_voice.py name_day --lang en,zh

# 只要英语，并清掉其它语言目录（四语约 8.4MB，单语约 2MB）
python tools/fetch_voice.py 311801 --lang en --prune

# 只看会下什么，不落盘
python tools/fetch_voice.py 311801 --dry-run
```

脚本从 UTTU 抓取，只依赖 Python 标准库和系统自带的 `curl`。它会顺带把角色页的台词写成同名 `.txt`（气泡用）；重复运行可续传，已下过的文件会跳过并补上台词。

下载完不用重启：设置 → 语音 →「重新扫描素材」即可让桌宠认出新的语音。

### 关于音质

源站只提供一种格式：**Ogg Vorbis，24kHz 单声道（约 58kbps）**，没有 wav / flac / 更高码率可挑。所以这里的做法是：

- 原样保存 `.ogg`，一个字节都不改
- 运行时由 NVorbis 解码成 float PCM，直接送声卡
- **不做** ogg→wav→mp3 这类转码（解码后重编码纯属白亏）

链路里没有第二次编码，这已经是该素材能拿到的最高保真。

## 配置

配置文件：`%AppData%\NameDayMascot\config.json`（macOS / Linux 为 `~/.config/NameDayMascot/`）

所有选项都能在设置面板里改，一般不需要手动编辑。改完重启生效。

日志同样在这个目录下的 `log.txt`，排查问题先看它。

## 从源码构建

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)。

```bash
# Windows
build.bat

# macOS / Linux
chmod +x build.sh && ./build.sh

# 或者直接
dotnet run

# 跑单元测试
dotnet test tests/NameDayMascot.Tests/NameDayMascot.Tests.csproj
```

打包成自包含单文件 exe：

```bash
dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true --self-contained true
```

推送到 GitHub 后，Actions 会自动在 `windows-latest` 上构建并跑单元测试；打一个 `v*` 标签还会用 Velopack 生成安装包和更新源，并自动发布 Release：

```bash
git tag v0.1.0
git push origin v0.1.0
```

本地想生成同样的 Velopack 安装包：

```bash
dotnet tool install -g vpk
vpk pack -u NameDayMascot -v 0.1.0 -p out -e NameDayMascot.exe -o releases
```

## 常见问题

**桌宠不见了**
按 `Ctrl + Y` 打开设置面板，或点托盘图标选「显示 / 隐藏桌宠」。如果是被拖到了屏幕外，重启程序会自动拉回主屏右下角。

**快捷键没反应**
打开 `<AppData>/NameDayMascot/log.txt` 看是否有 `[Key] 收到 ...` 记录。没有记录说明按键被系统或其他软件拦截了；有记录但不触发，检查绑定格式是否为 `修饰键 + Vc键名`（如 `Ctrl+Vc1`），设置面板里格式错误会标红。

**换了皮肤，部分快捷键不动了**
不同角色的动画名不一定通用。按键绑定里失效的动作会变红，删掉重新选即可。

**开了鼠标穿透后拖不动了**
穿透模式下点击会落到下层窗口，角色本身收不到鼠标事件。关掉穿透用设置面板或托盘操作。

## 许可

代码部分为 MIT（见 [LICENSE](LICENSE)）。`Assets/` 下的角色素材不在 MIT 范围内，版权归原权利方所有，仅供个人非商业使用。

- Spine 运行时来自 [esotericsoftware/spine-runtimes](https://github.com/esotericsoftware/spine-runtimes)（spine-csharp 4.2），遵循 Spine Runtime License
- 设置面板控件来自 [FluentAvaloniaUI](https://github.com/amwx/FluentAvalonia)（MIT）
- 安装与自动更新来自 [Velopack](https://github.com/velopack/velopack)（MIT）
- 角色素材来自 UTTU「命名日」系列
