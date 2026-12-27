// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;

namespace GUO.Renderer.Uohd;

/// <summary>Asks the player for a model pack and installs it. Copying and checking happen on a worker.</summary>
internal static class ModelPackPicker
{
    private const string Title = "Choose a GUO model pack";
    private static readonly string[] Filters = ["*.zip;GUO model pack"];
    private static bool _busy;

    internal static void Choose(Action<string> report)
    {
        if (_busy) return;
        if (DisplayServer.HasFeature(DisplayServer.Feature.NativeDialogFile))
        {
            DisplayServer.FileDialogShow(Title, "", "", false, DisplayServer.FileDialogMode.OpenFile, Filters,
                Callable.From<bool, string[], int>((ok, paths, _) =>
                {
                    if (ok && paths.Length > 0) Install(paths[0], report);
                }));
            return;
        }
        var dialog = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile, Access = FileDialog.AccessEnum.Filesystem,
            Filters = Filters, Title = Title, UseNativeDialog = false
        };
        dialog.FileSelected += path =>
        {
            Install(path, report);
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        Client.Game.AddChild(dialog);
        dialog.PopupCentered(new Vector2I(720, 480));
    }

    private static async void Install(string path, Action<string> report)
    {
        _busy = true;
        try
        {
            report("Checking the models...");
            report(await ModelPackFile.InstallAsync(path));     // back on the main thread, by Godot's own context
        }
        finally { _busy = false; }
    }
}
