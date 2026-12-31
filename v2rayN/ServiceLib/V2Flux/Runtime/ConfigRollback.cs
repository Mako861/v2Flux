#nullable enable
using ServiceLib.V2Flux.Security;

namespace ServiceLib.V2Flux.Runtime;

internal sealed class ConfigRollback
{
    private const string _tag = "CoreHandler";
    private readonly string _target;
    private readonly bool _originalExisted;
    private string? _backup;
    private bool _targetChanged;
    private bool _finished;

    internal ConfigRollback(string target)
    {
        _target = target;
        try
        {
            // Unlike File.Exists, this does not treat an access error as a missing file.
            File.GetAttributes(target);
        }
        catch (FileNotFoundException)
        {
            _originalExisted = false;
            return;
        }

        var backup = $"{target}.{Guid.NewGuid():N}.v2fl-rollback";
        try
        {
            FileAclHelper.CopyFileOwnerOnly(target, backup);
            _backup = backup;
            _originalExisted = true;
        }
        catch
        {
            DeleteTemporaryConfig(backup, "rollback");
            throw;
        }
    }

    internal void InstallCandidate(string candidate)
    {
        _targetChanged |= ClearReadOnly(_target);
        File.Move(candidate, _target, overwrite: true);
        _targetChanged = true;
        Utils.RestrictSensitiveFile(_target);
    }

    /// <summary>
    /// Restores the target to its pre-install state (moves the backup back or removes
    /// the target if it did not originally exist). Returns false only if restoration
    /// fails or a backup is unexpectedly missing for an existing original file.
    /// </summary>
    internal bool Restore()
    {
        if (!_targetChanged)
        {
            return true;
        }
        if (_originalExisted && _backup is null)
        {
            return false;
        }

        try
        {
            RestoreTarget();
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: could not restore {Path.GetFileName(_target)}: {ex.GetType().Name}");
            return false;
        }
    }

    internal void Finish(bool started)
    {
        if (_finished)
        {
            return;
        }

        if (started || !_targetChanged)
        {
            DeleteTemporaryConfig(_backup, "rollback");
            _backup = null;
            _targetChanged = false;
            _finished = true;
            return;
        }

        if (_originalExisted && _backup is null)
        {
            Logging.SaveLog($"{_tag}: could not roll back {Path.GetFileName(_target)}: backup is missing");
            return;
        }

        try
        {
            RestoreTarget();
            _finished = true;
            Logging.SaveLog($"{_tag}: rolled back {Path.GetFileName(_target)} after failed startup");
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: could not roll back {Path.GetFileName(_target)}: {ex.GetType().Name}; backup: {_backup ?? "none"}");
        }
    }

    private void RestoreTarget()
    {
        ClearReadOnly(_target);
        if (!_originalExisted)
        {
            File.Delete(_target);
        }
        else
        {
            File.Move(_backup!, _target, overwrite: true);
            _backup = null;
            Utils.RestrictSensitiveFile(_target);
        }
        _targetChanged = false;
    }

    internal static string CandidatePath(string target)
        => Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}.candidate-{Guid.NewGuid():N}{Path.GetExtension(target)}");

    internal static bool ClearReadOnly(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) == 0)
        {
            return false;
        }
        var writableAttributes = attributes & ~FileAttributes.ReadOnly;
        File.SetAttributes(path, writableAttributes == 0 ? FileAttributes.Normal : writableAttributes);
        return true;
    }

    internal static void DeleteTemporaryConfig(string? path, string kind)
    {
        if (path is null)
        {
            return;
        }
        try
        {
            ClearReadOnly(path);
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: could not remove {kind} config: {ex.GetType().Name}");
        }
    }
}
