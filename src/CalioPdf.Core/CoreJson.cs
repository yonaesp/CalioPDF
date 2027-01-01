using System.Text.Json;
using System.Text.Json.Serialization;
using CalioPdf.Core.Fonts;
using CalioPdf.Core.Overlay;

namespace CalioPdf.Core;

/// <summary>Cómo se escriben y se leen en JSON nuestros datos, decidido al compilar: sin mirar los tipos por dentro al arrancar, que es lento y no vale en código máquina.</summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, UseStringEnumConverter = true)]
[JsonSerializable(typeof(OverlaySpec))]
internal sealed partial class SpecJson : JsonSerializerContext;

[JsonSerializable(typeof(SystemFontIndex.CacheFile))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(List<KeptMark>))]
internal sealed partial class CoreJson : JsonSerializerContext;
