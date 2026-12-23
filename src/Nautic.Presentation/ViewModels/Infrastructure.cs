using CommunityToolkit.Mvvm.ComponentModel;
using Nautic.Presentation.Localization;

namespace Nautic.Presentation.ViewModels;

public abstract class LocalizedObject : ObservableObject
{
    protected LocalizedObject(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        L = localizer;
        L.LanguageChanged += (_, _) => OnLanguageChanged();
    }

    protected Localizer L { get; }

    protected virtual void OnLanguageChanged() => OnPropertyChanged(string.Empty);
}

public sealed class LocalizedOption<T> : LocalizedObject
{
    private readonly string? labelKey;
    private readonly string? fixedLabel;

    internal LocalizedOption(Localizer localizer, T value, string? labelKey, string? fixedLabel)
        : base(localizer)
    {
        Value = value;
        this.labelKey = labelKey;
        this.fixedLabel = fixedLabel;
    }

    public T Value { get; }

    public string Label => fixedLabel ?? L.Get(labelKey!);

    public override string ToString() => Label;
}

public static class LocalizedOption
{
    public static LocalizedOption<T> Keyed<T>(Localizer localizer, T value, string labelKey) =>
        new(localizer, value, labelKey, null);

    public static LocalizedOption<T> Fixed<T>(Localizer localizer, T value, string label) =>
        new(localizer, value, null, label);
}

public sealed partial class Notices : LocalizedObject
{
    private string? key;
    private object?[] arguments = [];

    public Notices(Localizer localizer)
        : base(localizer)
    {
    }

    public string? Message => key is null ? null : arguments.Length == 0 ? L.Get(key) : L.Format(key, arguments);

    [ObservableProperty]
    public partial int Sequence { get; private set; }

    public void Show(string resourceKey, params object?[] args)
    {
        ArgumentException.ThrowIfNullOrEmpty(resourceKey);
        key = resourceKey;
        arguments = args ?? [];
        OnPropertyChanged(nameof(Message));
        Sequence++;
    }
}

public interface IDialogService
{
    void Show(DialogViewModel dialog);
}

public abstract class DialogViewModel : LocalizedObject
{
    protected DialogViewModel(Localizer localizer, string titleKey)
        : base(localizer)
    {
        ArgumentException.ThrowIfNullOrEmpty(titleKey);
        TitleKey = titleKey;
        Close = new CommunityToolkit.Mvvm.Input.RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
    }

    public event EventHandler? CloseRequested;

    public string TitleKey { get; }

    public string Title => L.Get(TitleKey);

    public CommunityToolkit.Mvvm.Input.IRelayCommand Close { get; }
}

public sealed record AppInfo(string Version, Action? OpenLicenses = null);
