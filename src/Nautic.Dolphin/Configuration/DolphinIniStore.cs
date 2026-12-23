using System.Globalization;
using System.Security.Cryptography;

namespace Nautic.Dolphin.Configuration;

public sealed record DolphinIniState(string IniPath, byte[]? Bytes, string Fingerprint)
{
    public bool FileExists => Bytes is not null;

    public IniDocument Document() => Bytes is null ? IniDocument.Empty() : IniDocument.Parse(Bytes);
}

public enum IniSaveStatus
{
    Saved,

    UnsupportedFormat,

    Unchanged,

    DolphinRunning,

    ChangedOnDisk,

    ProfileMissing,

    Failed,
}

public sealed record IniSaveResult(IniSaveStatus Status, DolphinIniState? Current, string? Error = null);

public sealed class DolphinIniStore(string profileDirectory, string backupDirectory, IDolphinActivity activity, TimeProvider? time = null)
{
    public const string ConfigFolder = "Config";
    public const string IniFileName = "Dolphin.ini";
    public const int BackupsKept = 10;

    public const string UnsupportedFormat = "Dolphin.ini is not plain UTF-8 text with one kind of line ending; it was not changed.";

    private const string AbsentFingerprint = "absent";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string ProfileDirectory { get; } = profileDirectory;

    public string IniPath => Path.Combine(ProfileDirectory, ConfigFolder, IniFileName);

    public DolphinIniState Read() => State(ReadBytes());

    public IniSaveResult Save(string basisFingerprint, Action<IniDocument> apply, Func<IniDocument, bool> isApplied)
    {
        ArgumentNullException.ThrowIfNull(basisFingerprint);
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(isApplied);
        if (!Directory.Exists(ProfileDirectory))
        {
            return new IniSaveResult(IniSaveStatus.ProfileMissing, null);
        }

        if (activity.IsDolphinRunning())
        {
            return new IniSaveResult(IniSaveStatus.DolphinRunning, null);
        }

        string? temporary = null;
        try
        {
            byte[]? original = ReadBytes();
            var current = State(original);
            if (current.Fingerprint != basisFingerprint)
            {
                return new IniSaveResult(IniSaveStatus.ChangedOnDisk, current);
            }

            if (original is not null && !IniDocument.Parse(original).ToBytes().AsSpan().SequenceEqual(original))
            {
                return new IniSaveResult(IniSaveStatus.UnsupportedFormat, current, UnsupportedFormat);
            }

            var ini = current.Document();
            if (original is null && isApplied(ini))
            {
                return new IniSaveResult(IniSaveStatus.Unchanged, current);
            }

            apply(ini);
            byte[] updated = ini.ToBytes();
            if (original is not null && updated.AsSpan().SequenceEqual(original))
            {
                return new IniSaveResult(IniSaveStatus.Unchanged, current);
            }

            if (original is not null)
            {
                Backup(original);
            }

            string folder = Path.GetDirectoryName(IniPath)!;
            Directory.CreateDirectory(folder);
            temporary = Path.Combine(folder, $"{IniFileName}.nautic-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(updated);
                stream.Flush(flushToDisk: true);
            }

            if (Fingerprint(ReadBytes()) != current.Fingerprint)
            {
                return new IniSaveResult(IniSaveStatus.ChangedOnDisk, Read());
            }

            File.Move(temporary, IniPath, overwrite: true);
            temporary = null;
            var written = Read();
            return isApplied(written.Document())
                ? new IniSaveResult(IniSaveStatus.Saved, written)
                : new IniSaveResult(IniSaveStatus.Failed, written, "The saved file does not contain the expected values.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new IniSaveResult(IniSaveStatus.Failed, null, ex.Message);
        }
        finally
        {
            if (temporary is not null)
            {
                TryDelete(temporary);
            }
        }
    }

    private byte[]? ReadBytes()
    {
        if (!File.Exists(IniPath))
        {
            return null;
        }

        using var stream = new FileStream(IniPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private DolphinIniState State(byte[]? bytes) => new(IniPath, bytes, Fingerprint(bytes));

    private static string Fingerprint(byte[]? bytes) => bytes is null ? AbsentFingerprint : Convert.ToHexString(SHA256.HashData(bytes));

    private void Backup(byte[] original)
    {
        Directory.CreateDirectory(backupDirectory);
        string stamp = _time.GetLocalNow().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string target = Path.Combine(backupDirectory, $"Dolphin-{stamp}.ini");
        for (int n = 2; File.Exists(target); n++)
        {
            target = Path.Combine(backupDirectory, $"Dolphin-{stamp}-{n}.ini");
        }

        File.WriteAllBytes(target, original);
        foreach (string old in Directory.EnumerateFiles(backupDirectory, "Dolphin-*.ini")
                     .OrderByDescending(f => f, StringComparer.Ordinal)
                     .Skip(BackupsKept))
        {
            TryDelete(old);
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
