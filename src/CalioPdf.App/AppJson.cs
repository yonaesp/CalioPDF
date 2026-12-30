using System.Text.Json.Serialization;
using CalioPdf.App.Views;

namespace CalioPdf.App;

/// <summary>Los ajustes en JSON, decidido al compilar (como <c>CoreJson</c>).</summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Preferences))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(MainWindow.Placement))]
[JsonSerializable(typeof(MainWindow.Rescue))]
internal sealed partial class AppJson : JsonSerializerContext;
