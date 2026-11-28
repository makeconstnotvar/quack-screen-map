#if TOOLS
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Godot;
using FileAccess = Godot.FileAccess;

namespace Quack.ScreenMap;

internal static class ScreenClipboard
{
    private const string MacCopyPng = """
        ObjC.import('AppKit');
        function run(argv) {
            const png = $.NSData.dataWithContentsOfFile(argv[0]);
            if (png.length === 0) throw Error('Cannot read screen PNG');
            const item = $.NSPasteboardItem.alloc.init;
            if (!item.setDataForType(png, $.NSPasteboardTypePNG)) throw Error('Cannot prepare screen PNG');
            const pasteboard = $.NSPasteboard.generalPasteboard;
            pasteboard.clearContents;
            if (!pasteboard.writeObjects($.NSArray.arrayWithObject(item))) throw Error('Cannot write screen PNG to the pasteboard');
        }
        """;

    public static bool IsAvailable => OS.HasFeature("macos");

    public static bool IsCopyShortcut(InputEvent input) =>
        IsAvailable && input is InputEventKey && input.IsActionPressed("ui_copy", exactMatch: true);

    public static bool CopyPng(Texture2D snapshot)
    {
        var path = snapshot.ResourcePath;
        string temporary = null;
        try
        {
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !FileAccess.FileExists(path))
            {
                temporary = Path.Combine(Path.GetTempPath(), $"quack-screen-map-{Guid.NewGuid():N}.png");
                using var image = snapshot.GetImage();
                if (image == null || image.IsEmpty()
                    || (image.IsCompressed() && image.Decompress() != Error.Ok)
                    || image.SavePng(temporary) != Error.Ok)
                {
                    GD.PushWarning("Could not encode the screen preview for the clipboard.");
                    return false;
                }
                path = temporary;
            }
            else path = ProjectSettings.GlobalizePath(path);

            var start = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardError = true };
            foreach (var argument in new[] { "-l", "JavaScript", "-e", MacCopyPng, path })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            var error = process.StandardError.ReadToEnd().Trim();
            process.WaitForExit();
            if (process.ExitCode != 0) GD.PushWarning("Could not copy the screen preview. " + error);
            return process.ExitCode == 0;
        }
        catch (Win32Exception error)
        {
            GD.PushWarning("Could not open the macOS pasteboard. " + error.Message);
            return false;
        }
        finally
        {
            if (temporary != null) File.Delete(temporary);
        }
    }
}
#endif
