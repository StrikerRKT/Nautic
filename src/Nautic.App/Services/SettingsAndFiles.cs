using System.IO;
using System.Windows;
using Nautic.Core.Settings;
using Nautic.Presentation.Services;
using Microsoft.Win32;

namespace Nautic.App.Services;

internal sealed class SettingsService(SettingsStore store) : ISettingsService
{
    public SettingsLoadResult Load() => store.Load();

    public void Save(AppSettings settings) => store.Save(settings);
}

internal sealed class FileDialogs(Nautic.Presentation.Localization.Localizer localizer) : IFileDialogs
{
    public string? OpenFile(FileKind kind, string? current)
    {
        var dialog = new OpenFileDialog
        {
            Filter = kind switch
            {
                FileKind.DolphinExecutable => "Dolphin.exe|Dolphin.exe|*.exe|*.exe",
                FileKind.Image => "PNG, JPEG, BMP, GIF, TIFF|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|*.*|*.*",
                _ => "IPL.bin|*.bin|*.*|*.*",
            },
            CheckFileExists = true,
            InitialDirectory = ExistingFolder(current),
        };
        return dialog.ShowDialog(Owner()) == true ? dialog.FileName : null;
    }

    public string? OpenFolder(string? current)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = ExistingFolder(current) };
        return dialog.ShowDialog(Owner()) == true ? dialog.FolderName : null;
    }

    public RgbColor? ChooseColor(RgbColor initial)
    {
        var picker = new Nautic.Presentation.ViewModels.ColorPickerDialogViewModel(localizer, initial);
        new Nautic.App.Views.DialogService().Show(picker);
        return picker.Result;
    }

    private static Window? Owner() => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;

    private static string ExistingFolder(string? current)
    {
        if (string.IsNullOrWhiteSpace(current))
        {
            return string.Empty;
        }

        try
        {
            string full = Path.GetFullPath(current.Trim().Trim('"'));
            string? folder = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            return folder is not null && Directory.Exists(folder) ? folder : string.Empty;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }
}
