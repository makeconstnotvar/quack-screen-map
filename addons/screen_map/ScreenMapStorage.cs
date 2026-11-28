#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;
using File = System.IO.File;

namespace Quack.ScreenMap;

public sealed class ScreenMapDocument
{
    [JsonRequired]
    public int Version { get; set; } = 1;
    [JsonRequired]
    public List<ScreenMapEntry> Screens { get; set; } = new();
    [JsonRequired]
    public List<ScreenMapRoute> Routes { get; set; } = new();
}

public sealed class ScreenMapEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Group { get; set; } = "";
    public string Section { get; set; } = "";
    public string ScenePath { get; set; } = "";
    public string ImagePath { get; set; } = "";
}

public sealed class ScreenMapRoute
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Label { get; set; } = "";
    public string Condition { get; set; } = "";
    public string Effect { get; set; } = "Crossfade";
    public float Duration { get; set; } = 0.25f;
}

internal static class ScreenMapStorage
{
    public const string ProjectPath = "res://screen_map.json";
    public const string DemoPath = "res://addons/screen_map/demo/map.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    public static ScreenMapDocument Load(string path) => Load(path, out _);

    public static ScreenMapDocument Load(string path, out string revision)
    {
        var bytes = File.ReadAllBytes(ProjectSettings.GlobalizePath(path));
        var document = JsonSerializer.Deserialize<ScreenMapDocument>(bytes, Json);
        Validate(document);
        revision = Revision(bytes);
        return document;
    }

    public static string GetRevision(string path)
    {
        try { return Revision(File.ReadAllBytes(ProjectSettings.GlobalizePath(path))); }
        catch (FileNotFoundException) { return null; }
    }

    public static string Save(string path, ScreenMapDocument document, string expectedRevision)
    {
        Validate(document);
        var destination = ProjectSettings.GlobalizePath(path);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document, Json) + "\n");
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (GetRevision(path) != expectedRevision)
                throw new IOException("screen_map.json changed on disk. Reload the map to use that revision.");
            File.Move(temporary, destination, true);
            return Revision(bytes);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string Revision(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    private static void Validate(ScreenMapDocument document)
    {
        if (document?.Version != 1 || document.Screens == null || document.Routes == null)
            throw new InvalidDataException("Expected a version 1 map with a screens list and a routes list.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var screen in document.Screens)
        {
            if (screen == null || string.IsNullOrWhiteSpace(screen.Id) || !ids.Add(screen.Id))
                throw new InvalidDataException("Screen IDs must be unique and nonempty.");
            if (string.IsNullOrWhiteSpace(screen.Title) || screen.Group == null || screen.Section == null)
                throw new InvalidDataException($"Screen '{screen.Id}' has invalid metadata.");
            if (!IsProjectPath(screen.ScenePath) || !IsProjectPath(screen.ImagePath))
                throw new InvalidDataException($"Screen '{screen.Id}' must use resource paths within the project.");
        }

        foreach (var route in document.Routes)
        {
            if (route == null || !ids.Contains(route.From ?? "") || !ids.Contains(route.To ?? ""))
                throw new InvalidDataException("Every transition must connect two screens in this map.");
            if (route.Label == null || route.Condition == null || string.IsNullOrWhiteSpace(route.Effect)
                || !float.IsFinite(route.Duration) || route.Duration < 0)
                throw new InvalidDataException($"Transition '{route.From}' → '{route.To}' has invalid metadata.");
        }
    }

    private static bool IsProjectPath(string path)
    {
        if (path == "") return true;
        if (path == null || !path.StartsWith("res://", StringComparison.Ordinal) || path.Contains('\\'))
            return false;
        foreach (var part in path[6..].Split('/'))
            if (part is "" or "." or "..") return false;
        return true;
    }
}
#endif
