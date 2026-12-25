using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using AppPort.Core;

namespace AppPort.Desktop;

internal static class BackupDrop
{
    // Drag-over runs repeatedly. Only inspect the file list here, never open or verify a package.
    public static string? GetPath(DragEventArgs args)
    {
        try
        {
            if ((args.AllowedEffects & DragDropEffects.Copy) == 0 ||
                args.Data.GetData(DataFormats.FileDrop, autoConvert: false) is not string[] { Length: 1 } paths)
                return null;

            var path = paths[0];
            return PathPolicy.IsLocalAbsolute(path) && Path.GetExtension(path).Equals(".arca", StringComparison.OrdinalIgnoreCase)
                ? path : null;
        }
        catch (Exception exception) when (exception is ExternalException or IOException or ArgumentException)
        {
            return null;
        }
    }
}
