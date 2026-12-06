# EdgeTTS

面向 .NET（Windows）的 Microsoft Edge 朗读（Read Aloud）语音合成与音频播放类库。逻辑灵感源自 [ACT.FoxTTS](https://github.com/Noisyfox/ACT.FoxTTS)，独立重实现后持续维护；本地音频播放基于 [NAudio](https://github.com/naudio/NAudio) 实现。

## 环境要求

- 目标框架：`net10.0-windows`
- 运行依赖：`NAudio`（`2.2.1`），JSON 序列化采用 .NET 内置 `System.Text.Json`
- 内置资源：程序集内嵌 `voices.json`（资源名 `EdgeTTS.voices.json`）

## 主要特性

- 基于微软 Edge WebSocket 协议（`Sec-MS-GEC` V2）进行语音合成，输出 `audio-24khz-48kbitrate-mono-mp3`（MP3）音频
- 支持直接播放、获取内存字节数组以及单条或批量落盘缓存三种使用模式
- 内置磁盘缓存：以 `(Text, Voice, Speed, Pitch)` 的 SHA-256 哈希为文件名，采用临时文件原子写入、命中时刷新最后修改时间，并通过64路分段锁保障并发安全
- 支持实例级网络代理（`Proxy`）、合成总超时控制（`SynthesisTimeout`）以及瞬态网络异常自动重试（最多10次）
- 支持实时停止播放与取消正在进行的任务（`Stop()` / `CancellationToken`）
- 支持按地区与性别检索可用音色，并可从微软服务器在线拉取更新 `voices.json`
- 支持枚举与指定音频输出设备、文本发音替换表以及独立的 `AudioPlayer` 播放组件

## 快速开始

```csharp
using EdgeTTS;

using var engine = new EdgeTTSEngine();

// 使用默认设置异步播放语音
await engine.SpeakAsync("你好");

// 指定音色、语速、音调、音量与输出设备播放
await engine.SpeakAsync("你好", "zh-CN-XiaoxiaoNeural", speed: 110, pitch: 105, volume: 80, deviceID: -1);

// 仅合成语音并获取 MP3 字节数组（不落盘缓存）
var audioBytes = await engine.SynthesizeAudioAsync("你好", "zh-CN-XiaoxiaoNeural");
await File.WriteAllBytesAsync("speech.mp3", audioBytes);

// 合成并写入磁盘缓存，返回缓存文件路径
var filePath = await engine.GetAudioFileAsync("你好", "zh-CN-XiaoxiaoNeural");
```

除 `SpeakAsync` 与 `SynthesizeAsync` / `GetAudioFileAsync` 外，`EdgeTTSEngine` 还提供非阻塞的后台调用方法 `Speak(...)` 与 `Synthesize(...)`，适用于触发后无需等待完成的场景。

## 详细用法

### 引擎初始化与配置

构造函数支持可选的缓存目录、音色数据目录与日志回调配置：

```csharp
using System.Net;
using EdgeTTS;

using var engine = new EdgeTTSEngine
(
    cacheFolder: "audio-cache",
    voiceFolder: "voices",
    logHandler: Console.WriteLine
)
{
    Proxy            = new WebProxy("http://127.0.0.1:7890"),
    SynthesisTimeout = TimeSpan.FromSeconds(15)
};
```

- `cacheFolder`：磁盘缓存目录，默认为 `%LocalAppData%\EdgeTTSCache`
- `voiceFolder`：`voices.json` 读取与写入目录，默认为 `AppContext.BaseDirectory`
- `logHandler`：日志输出委托 `Action<string>?`，日志消息带有 `[EdgeTTS]` 前缀
- `Proxy`：`IWebProxy?` 实例属性，同时作用于语音合成 WebSocket 连接与在线音色列表拉取
- `SynthesisTimeout`：单次合成（含重试）的总超时时间，默认10秒，可设为 `Timeout.InfiniteTimeSpan`；超时后抛出 `TimeoutException`

### 合成与播放设置（`EdgeTTSSettings`）

| 属性 | 类型 | 默认值 | 说明 |
| :--- | :--- | :--- | :--- |
| `Voice` | `string` | `"zh-CN-YunyangNeural"` | 音色短名称（`ShortName`） |
| `Speed` | `int` | `100` | 语速，有效范围1–200，100表示正常语速 |
| `Pitch` | `int` | `100` | 音调，有效范围1–200，100表示正常音调 |
| `Volume` | `int` | `100` | 播放音量，有效范围0–100，仅作用于本地播放，不影响缓存键 |
| `DeviceID` | `int` | `-1` | 音频输出设备编号，`-1` 表示系统默认设备 |
| `PhonemeReplacements` | `Dictionary<string, string>` | 内置常见词条映射 | 文本发音替换表，合成前执行字符串替换 |

```csharp
using EdgeTTS;
using EdgeTTS.Models;

var settings = new EdgeTTSSettings("zh-CN-XiaoxiaoNeural", speed: 110, pitch: 100, volume: 80, deviceID: -1)
{
    PhonemeReplacements = new Dictionary<string, string>
    {
        ["专有名词"] = "读音替换"
    }
};

// 深拷贝设置对象
var cloned = settings.Clone();

await engine.SpeakAsync("测试专有名词朗读", cloned, cancellationToken);
```

### 批量预合成

`GetAudioFilesAsync`（或等效方法 `SynthesizeAsync`）支持并发预合成多个文本并缓存至磁盘。方法会自动过滤空白文本并按序去重，返回文本与对应缓存文件路径的字典：

```csharp
var texts = new[] { "第一条提示", "第二条提示", "第三条提示" };

var files = await engine.GetAudioFilesAsync
(
    texts,
    settings,
    maxConcurrency: 4,
    progressCallback: (completed, total) => Console.WriteLine($"{completed}/{total}"),
    cancellationToken: cancellationToken
);
```

### 停止与生命周期管理

- `Stop()`：立即停止所有正在播放的 `AudioPlayer` 实例，并取消引擎内部当前所有正在进行的合成与播放任务
- `Dispose()`：停止活动播放器、取消进行中的任务并释放内部资源；对象释放后继续调用公开方法将抛出 `ObjectDisposedException`

### 音色查询与在线更新

`EdgeTTSEngine` 优先从 `VoiceFolder` 下的 `voices.json` 读取音色配置；若该文件不存在，则自动读取程序集内嵌的 `EdgeTTS.voices.json`。

- `Voices`：按本地化地区显示名（`LocaleInfo.DisplayName`）与性别（`Gender`）分组的字典，并优先排列与当前系统 UI 文化匹配的地区
- `FindVoices(string? locale = null, string? gender = null)`：按地区代码（如 `"zh-CN"`）与性别（如 `"Female"`）筛选音色列表
- `GetVoice(string shortName)`：按短名称忽略大小写精确查询单个音色信息
- `ReloadVoicesData()`：从磁盘或内嵌资源重新加载音色数据并刷新 `Voices`
- `RefreshVoicesAsync(CancellationToken cancellationToken)`：从微软服务器在线获取最新音色列表，原子写入 `VoiceFolder/voices.json` 后自动重载，返回获取到的音色数量

```csharp
var zhVoices = engine.FindVoices(locale: "zh-CN", gender: "Female");
var xiaoxiao = engine.GetVoice("zh-CN-XiaoxiaoNeural");

// 从微软服务器在线更新 voices.json
var count = await engine.RefreshVoicesAsync(cancellationToken);
```

### 音频输出设备与独立播放器

- `AudioDevices`：获取当前可用的音频输出设备字典（键为设备编号 `ID`，值为 `AudioDevice`）
- `ReloadAudioDevicesData()`：重新枚举系统音频输出设备并刷新 `AudioDevices`
- `EdgeTTSEngine.GetDefaultAudioDeviceID()`：静态方法，获取系统默认多媒体输出设备的编号，无法匹配时返回 `-1`

若需直接播放已有本地音频文件，可使用 `EdgeTTS.Common.AudioPlayer`（实现 `IDisposable` 与 `IAsyncDisposable`）：

```csharp
using EdgeTTS.Common;

// 便捷静态播放
await AudioPlayer.PlayAudioAsync("speech.mp3", volume: 80, audioDeviceID: -1, cancellationToken);

// 实例控制与状态查询
await using var player = new AudioPlayer("speech.mp3", audioDeviceID: -1);
var playTask = player.PlayAsync(volume: 100, cancellationToken);
// 可读取 player.IsPlaying、player.CurrentPosition、player.Duration，或调用 player.Stop()
await playTask;
```

## 缓存与重试机制

- **缓存键与并发控制**：`GetAudioFileAsync`、`GetAudioFilesAsync`、`SynthesizeAsync` 与 `SpeakAsync` 均会基于替换并转义后的文本以及 `Voice`、`Speed`、`Pitch` 计算 SHA-256 作为缓存文件名（`{hash}.mp3`），`Volume` 与 `DeviceID` 不参与缓存键计算。写入时采用临时文件配合 `File.Move` 原子替换；命中缓存时会刷新文件的最后修改时间（UTC），便于外部按最近使用时间清理缓存。`SynthesizeAudioAsync` 直接返回内存字节数组，不读写磁盘缓存。
- **超时与重试**：对微软 WebSocket 接口发起合成时，若遇到瞬态 `IOException` 或 `WebSocketException`，会自动按线性递增间隔（1秒至9秒）重试，最多尝试10次；所有重试共享单次 `SynthesisTimeout` 超时上限。

## 致谢

- [ACT.FoxTTS](https://github.com/Noisyfox/ACT.FoxTTS)：提供核心协议与思路来源
- [NAudio](https://github.com/naudio/NAudio)：提供 Windows 音频设备枚举与播放能力

## 许可证

本项目基于 [MIT License](LICENSE) 开源。
