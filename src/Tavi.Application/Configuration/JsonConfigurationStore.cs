using System.Globalization;
using Tavi.Application.Ports;
using Tavi.Core;
using Tavi.Core.Model;
using Tavi.Core.Serialization;
using Tavi.Core.Validation;

namespace Tavi.Application.Configuration;

/// <summary>
/// Settings persistence with these invariants: a valid file is never replaced by a partial write (temp file in the same
/// directory, flushed, then <see cref="File.Replace(string,string,string?)"/> which also keeps the previous file as
/// <c>.bak</c>); an unusable file is never overwritten until the user picks a recovery action; only one Tavi instance
/// holds the writer lock. Secrets cannot reach this layer because the model has no field for them.
/// </summary>
public sealed class JsonConfigurationStore : IConfigurationStore
{
    private readonly string _directory;
    private readonly SemaphoreSlim _io = new(1, 1);
    private readonly TimeProvider _time;
    private FileStream? _writerLock;
    private bool _readOnly;
    private bool _recoveryPending;

    public JsonConfigurationStore(string directory, TimeProvider? timeProvider = null)
    {
        _directory = directory;
        _time = timeProvider ?? TimeProvider.System;
        FilePath = Path.Combine(directory, "settings.json");
    }

    public string FilePath { get; }
    private string BackupPath => FilePath + ".bak";
    private string LockPath => Path.Combine(_directory, "settings.lock");

    public async Task<ConfigLoadResult> LoadAsync(CancellationToken cancellationToken)
    {
        await _io.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            AcquireWriterLock();
            // Only the writer-lock holder may clean up; a read-only instance could delete a temp file that is being committed.
            if (!_readOnly) CleanStaleTempFiles();

            if (!File.Exists(FilePath))
            {
                return new ConfigLoadResult(
                    _readOnly ? ConfigLoadStatus.ReadOnly : ConfigLoadStatus.CreatedDefault,
                    new TaviConfig(), _readOnly ? LockedMessage : null, BackupUsable());
            }

            var primary = await ReadAndValidateAsync(FilePath, cancellationToken).ConfigureAwait(false);
            if (primary.Success)
            {
                return new ConfigLoadResult(_readOnly ? ConfigLoadStatus.ReadOnly : ConfigLoadStatus.Loaded, primary.Value!, _readOnly ? LockedMessage : null, BackupUsable());
            }

            // An unreadable primary blocks saving until the user decides, so neither the corrupt file nor the backup is lost.
            _recoveryPending = !_readOnly;
            return new ConfigLoadResult(ConfigLoadStatus.NeedsRecovery, new TaviConfig(), primary.Error!.Message, BackupUsable());
        }
        finally
        {
            _io.Release();
        }
    }

    public async Task<Result> SaveAsync(TaviConfig config, CancellationToken cancellationToken)
    {
        await _io.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_readOnly) return Result.Fail("readOnly", LockedMessage);
            if (_recoveryPending) return Result.Fail("recoveryPending", "The settings file needs recovery first; saving is blocked so nothing is overwritten.");
            return await WriteAtomicAsync(config, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _io.Release();
        }
    }

    public async Task<Result<TaviConfig>> RecoverFromBackupAsync(CancellationToken cancellationToken)
    {
        await _io.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_readOnly) return Result<TaviConfig>.Fail("readOnly", LockedMessage);
            var backup = await ReadAndValidateAsync(BackupPath, cancellationToken).ConfigureAwait(false);
            if (!backup.Success) return backup;

            PreserveUnusableFile();
            File.Copy(BackupPath, FilePath, overwrite: true);
            _recoveryPending = false;
            return backup;
        }
        finally
        {
            _io.Release();
        }
    }

    public async Task<Result<TaviConfig>> StartEmptyKeepingCorruptFileAsync(CancellationToken cancellationToken)
    {
        await _io.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_readOnly) return Result<TaviConfig>.Fail("readOnly", LockedMessage);
            PreserveUnusableFile();
            _recoveryPending = false;
            return Result<TaviConfig>.Ok(new TaviConfig());
        }
        finally
        {
            _io.Release();
        }
    }

    public async Task<Result> BackupCurrentAsync(CancellationToken cancellationToken)
    {
        await _io.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath)) return Result.Ok;
            var target = FilePath + ".before-import-" + _time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            File.Copy(FilePath, target, overwrite: true);
            return Result.Ok;
        }
        catch (IOException ex)
        {
            return Result.Fail("io", ex.Message, ex.HResult);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Result.Fail("accessDenied", ex.Message);
        }
        finally
        {
            _io.Release();
        }
    }

    public void Dispose()
    {
        _writerLock?.Dispose();
        _writerLock = null;
        _io.Dispose();
    }

    private const string LockedMessage = "Another Tavi instance is writing the settings; this instance is read-only.";

    private void AcquireWriterLock()
    {
        if (_writerLock is not null) return;
        try
        {
            _writerLock = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            _readOnly = true;
        }
    }

    private async Task<Result> WriteAtomicAsync(TaviConfig config, CancellationToken cancellationToken)
    {
        var validation = ConfigValidator.Validate(config);
        if (!validation.IsValid)
        {
            var first = validation.Issues[0];
            return Result.Fail("invalid", $"{first.Path}: {first.Message}");
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(ConfigSerializer.Serialize(config));
        if (bytes.Length > Limits.MaxFileBytes) return Result.Fail("tooLarge", "The settings would exceed the size limit.");

        var temp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(_directory);
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            // Point of no return for this save: before this line the live file is untouched.
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, BackupPath, ignoreMetadataErrors: true);
            else File.Move(temp, FilePath);
            return Result.Ok;
        }
        catch (OperationCanceledException)
        {
            TryDelete(temp);
            throw;
        }
        catch (IOException ex)
        {
            TryDelete(temp);
            return Result.Fail("io", ex.Message, ex.HResult);
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDelete(temp);
            return Result.Fail("accessDenied", ex.Message);
        }
    }

    private static async Task<Result<TaviConfig>> ReadAndValidateAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return Result<TaviConfig>.Fail("missing", "The file does not exist.");
            var info = new FileInfo(path);
            if (info.Length > Limits.MaxFileBytes) return Result<TaviConfig>.Fail("tooLarge", "The settings file is larger than the allowed size.");
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var parsed = ConfigSerializer.Deserialize(bytes);
            if (!parsed.Success) return parsed;
            // Older files stored 36, outside the current 12–32 range. Clamp before validation so the file stays usable.
            var config = parsed.Value!;
            if (config.Dock.IconSizeDip is < 12 or > 32)
                config = config with { Dock = config.Dock with { IconSizeDip = Math.Clamp(config.Dock.IconSizeDip, 12, 32) } };
            var validation = ConfigValidator.Validate(config);
            return validation.IsValid
                ? Result<TaviConfig>.Ok(config)
                : Result<TaviConfig>.Fail("invalid", $"{validation.Issues[0].Path}: {validation.Issues[0].Message}");
        }
        catch (IOException ex)
        {
            return Result<TaviConfig>.Fail("io", ex.Message, ex.HResult);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Result<TaviConfig>.Fail("accessDenied", ex.Message);
        }
    }

    private bool BackupUsable()
    {
        try
        {
            if (!File.Exists(BackupPath)) return false;
            var bytes = File.ReadAllBytes(BackupPath);
            var parsed = ConfigSerializer.Deserialize(bytes);
            return parsed.Success && ConfigValidator.Validate(parsed.Value!).IsValid;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void PreserveUnusableFile()
    {
        if (!File.Exists(FilePath)) return;
        var target = FilePath + ".corrupt-" + _time.GetUtcNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        File.Move(FilePath, target, overwrite: true);
    }

    private void CleanStaleTempFiles()
    {
        // Left behind only when a previous process died between writing the temp file and committing it.
        foreach (var stale in Directory.EnumerateFiles(_directory, "settings.json.tmp-*")) TryDelete(stale);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
