using System.IO;
using System.Security.Cryptography;
using System.Text;
using NMSL.Client.Net;
using NMSL.Shared;
using NMSL.Shared.Protocol;

namespace NMSL.Client.Services;

/// <summary>
/// Pulls Client/Mod packages from the server over TCP chunks and applies them.
/// <list type="bullet">
/// <item>Client package → external <see cref="ClientSelfUpdate"/> (replace binaries + relaunch).</item>
/// <item>Mod package → %APPDATA%\NMSLBattlefield\Inject for mono inject.</item>
/// </list>
/// Only one <see cref="UpdateClient"/> should be attached to a connection at a time;
/// dispose after a one-shot post-login sync so a long-lived Settings client can own the bus.
/// Handlers ignore traffic unless this instance has an in-flight <see cref="CheckAndApplyAsync"/>.
/// </summary>
public sealed class UpdateClient : IDisposable
{
    private readonly ServerConnection _conn;
    private readonly object _gate = new();
    private FileStream? _writeStream;
    private string? _stagingPath;
    private UpdateComponent _activeComponent;
    private string _activeVersion = "";
    private string _expectedSha = "";
    private long _expectedSize;
    private long _received;
    private int _chunkSize = UpdateStoreChunkSize;
    private TaskCompletionSource<UpdateSyncResult>? _tcs;
    private CancellationTokenSource? _opCts;
    private CancellationTokenRegistration _ctReg;
    private CancellationToken _callerCt;
    private string _error = "";
    private bool _forceMod;
    private bool _clientUpdateLaunched;
    private bool _disposed;

    // Keep in sync with server UpdateStore.DefaultChunkSize without referencing Server.Core.
    private const int UpdateStoreChunkSize = 256 * 1024;

    /// <summary>
    /// Max idle time waiting for any server update reply (check / begin / chunk / end).
    /// Re-armed on each received protocol message so large downloads are not cut short.
    /// </summary>
    private const int OperationTimeoutMs = 90_000;

    public UpdateClient(ServerConnection conn)
    {
        _conn = conn;
        conn.UpdateCheckReceived += OnCheck;
        conn.UpdateDownloadBeginReceived += OnBegin;
        conn.UpdateChunkReceived += OnChunk;
        conn.UpdateDownloadEndReceived += OnEnd;
    }

    /// <summary>True while this instance owns an in-flight check/download (gates event handlers).</summary>
    private bool HasActiveOperation
    {
        get { lock (_gate) return _tcs != null; }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _conn.UpdateCheckReceived -= OnCheck;
        _conn.UpdateDownloadBeginReceived -= OnBegin;
        _conn.UpdateChunkReceived -= OnChunk;
        _conn.UpdateDownloadEndReceived -= OnEnd;
        try { _writeStream?.Dispose(); } catch { /* ignore */ }
        _writeStream = null;
        // Complete in-flight waiters without going through Fail (already tearing down).
        Complete(UpdateSyncResult.Failed);
    }

    public event Action<string>? StatusChanged;

    /// <summary>True when this process is about to exit for a client self-update.</summary>
    public bool ClientUpdateLaunched => _clientUpdateLaunched;

    /// <summary>Local client version reported to the server.</summary>
    public static string LocalClientVersion => ClientSelfUpdate.LocalVersion();

    /// <summary>
    /// Version of the inject payload last applied from the server.
    /// Reports 0.0.0 when missing so the server always offers the active package.
    /// </summary>
    public static string LocalModVersion() => InjectPayload.LocalVersion();

    /// <summary>
    /// Check for client/mod updates. Client package mismatches take priority
    /// (self-replace via updater). When <paramref name="forceMod"/> is true, or the
    /// inject payload is missing, the mod version is reported as 0.0.0 so the server
    /// re-sends the package.
    /// Honors <paramref name="ct"/> and an idle operation timeout if the server never replies.
    /// </summary>
    public Task<UpdateSyncResult> CheckAndApplyAsync(bool forceMod = false, CancellationToken ct = default)
    {
        TaskCompletionSource<UpdateSyncResult> tcs;
        CancellationTokenSource opCts;
        lock (_gate)
        {
            if (_disposed)
                return Task.FromResult(UpdateSyncResult.Failed);
            if (_tcs != null)
                return _tcs.Task;
            tcs = new TaskCompletionSource<UpdateSyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _tcs = tcs;
            _error = "";
            _clientUpdateLaunched = false;
            _forceMod = forceMod || !InjectPayload.IsReady();
            _callerCt = ct;
            opCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _opCts = opCts;
        }

        // Register outside the lock: already-cancelled tokens invoke the callback synchronously.
        var reg = opCts.Token.Register(static state =>
        {
            var self = (UpdateClient)state!;
            bool callerCancelled;
            lock (self._gate)
            {
                if (self._tcs == null)
                    return;
                callerCancelled = self._callerCt.IsCancellationRequested;
            }
            self.Fail(callerCancelled
                ? "Update cancelled."
                : "Update timed out waiting for the server.");
        }, this);

        lock (_gate)
        {
            if (_tcs != tcs)
            {
                // Completed synchronously during Register (e.g. already-cancelled token).
                try { reg.Dispose(); } catch { /* ignore */ }
                return tcs.Task;
            }
            _ctReg = reg;
        }

        ArmOperationTimeout();
        Status(_forceMod ? "Fetching packages from server…" : "Checking client/mod versions…");
        SendOrFail(new UpdateCheckRequest
        {
            ClientVersion = LocalClientVersion,
            ModVersion = _forceMod ? "0.0.0" : LocalModVersion(),
        }, "Failed to send update check (disconnected).");
        return tcs.Task;
    }

    /// <summary>Ensure the inject payload is present (download from server if needed).</summary>
    public Task<UpdateSyncResult> EnsureModAsync(CancellationToken ct = default)
        => CheckAndApplyAsync(forceMod: !InjectPayload.IsReady(), ct);

    private void OnCheck(UpdateCheckResponse m)
    {
        if (!HasActiveOperation)
            return;
        ArmOperationTimeout();
        // Client first: version mismatch must self-replace before anything else.
        UpdateOffer? client = m.Offers?.FirstOrDefault(o => o.Component == UpdateComponent.Client && o.Available);
        UpdateOffer? mod = m.Offers?.FirstOrDefault(o => o.Component == UpdateComponent.Mod && o.Available);

        if (client != null)
        {
            Status($"Client update required: local v{LocalClientVersion} → server v{client.Version}. Downloading…");
            SendOrFail(new UpdateDownloadRequest { Component = UpdateComponent.Client, Version = client.Version },
                "Failed to send download request (disconnected).");
            return;
        }

        if (mod != null)
        {
            Status($"Downloading mod v{mod.Version}…");
            SendOrFail(new UpdateDownloadRequest { Component = UpdateComponent.Mod, Version = mod.Version },
                "Failed to send download request (disconnected).");
            return;
        }

        if (!InjectPayload.IsReady())
        {
            Fail("Server has no mod package published. Ask the host to place NMSL.Mod.dll under Server\\Mod or publish a mod zip.");
            return;
        }

        Status("Up to date (client v" + LocalClientVersion + ", inject v" + LocalModVersion() + ").");
        Complete(UpdateSyncResult.Ok);
    }

    private void OnBegin(UpdateDownloadBegin m)
    {
        if (!HasActiveOperation)
            return;
        ArmOperationTimeout();
        if (!m.Ok)
        {
            Fail(m.Error);
            return;
        }
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "NMSLBattlefield", "Client", "updates", m.Component.ToString().ToLowerInvariant());
            Directory.CreateDirectory(dir);
            _stagingPath = Path.Combine(dir, m.Version.Replace('+', '_') + ".zip.partial");
            if (File.Exists(_stagingPath))
                File.Delete(_stagingPath);
            _writeStream = new FileStream(_stagingPath, FileMode.Create, FileAccess.Write, FileShare.None);
            _activeComponent = m.Component;
            _activeVersion = m.Version;
            _expectedSha = (m.Sha256 ?? "").ToLowerInvariant();
            _expectedSize = m.Size;
            _received = 0;
            _chunkSize = m.ChunkSize > 0 ? m.ChunkSize : UpdateStoreChunkSize;
            RequestNextChunk();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void OnChunk(UpdateChunk m)
    {
        if (!HasActiveOperation)
            return;
        ArmOperationTimeout();
        try
        {
            if (_writeStream == null)
                return;
            if (m.Offset != _received)
            {
                Fail("chunk offset mismatch");
                return;
            }
            _writeStream.Write(m.Data, 0, m.Data.Length);
            _received += m.Data.Length;
            if (_expectedSize > 0)
            {
                int pct = (int)Math.Min(100, (_received * 100) / _expectedSize);
                Status($"Downloading {_activeComponent} v{_activeVersion}… {pct}% ({_received}/{_expectedSize})");
            }
            else
            {
                Status($"Downloading {_activeComponent}… {_received} bytes");
            }
            if (_received < _expectedSize)
                RequestNextChunk();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void OnEnd(UpdateDownloadEnd m)
    {
        if (!HasActiveOperation)
            return;
        ArmOperationTimeout();
        try
        {
            _writeStream?.Flush();
            _writeStream?.Dispose();
            _writeStream = null;
            if (!m.Ok)
            {
                Fail(m.Error);
                return;
            }
            if (_stagingPath == null || !File.Exists(_stagingPath))
            {
                Fail("staging missing");
                return;
            }
            string finalPath = _stagingPath.Replace(".partial", "");
            if (File.Exists(finalPath))
                File.Delete(finalPath);
            File.Move(_stagingPath, finalPath);
            _stagingPath = null;

            string sha = Sha256File(finalPath);
            if (!string.Equals(sha, _expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                Fail("sha256 mismatch");
                return;
            }

            if (_activeComponent == UpdateComponent.Mod)
            {
                ApplyModZip(finalPath);
                if (!InjectPayload.IsReady())
                {
                    Fail("Mod package applied but inject payload still missing.");
                    return;
                }
                Status($"Mod ready v{_activeVersion}. Re-checking…");
                // Chain: maybe client update next (report real mod version now).
                _forceMod = false;
                SendOrFail(new UpdateCheckRequest
                {
                    ClientVersion = LocalClientVersion,
                    ModVersion = LocalModVersion(),
                }, "Failed to send update check (disconnected).");
                return;
            }

            // Client package: hand off to external updater (cannot overwrite self).
            Status($"Client v{_activeVersion} downloaded. Starting updater…");
            if (!ClientSelfUpdate.UpdaterPresent())
            {
                Fail("NMSL.Updater.exe is missing next to the client — cannot self-update. "
                    + "Reinstall from the latest package.");
                return;
            }
            if (!ClientSelfUpdate.TryLaunchAndExit(finalPath, _activeVersion))
            {
                Fail("Failed to launch NMSL.Updater. Reinstall from the latest package.");
                return;
            }
            _clientUpdateLaunched = true;
            Complete(UpdateSyncResult.ClientUpdating);
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void RequestNextChunk()
    {
        SendOrFail(new UpdateChunkRequest
        {
            Component = _activeComponent,
            Version = _activeVersion,
            Offset = _received,
        }, "Failed to send chunk request (disconnected).");
    }

    private bool SendOrFail(IMessage message, string errorIfSendFails)
    {
        if (_conn.Send(message))
            return true;
        Fail(errorIfSendFails);
        return false;
    }

    private void ArmOperationTimeout()
    {
        try
        {
            _opCts?.CancelAfter(OperationTimeoutMs);
        }
        catch (ObjectDisposedException)
        {
            // Operation already completed.
        }
    }

    private void ApplyModZip(string zipPath)
    {
        string? gamePath = null;
        try { gamePath = ClientSettings.Load().GamePath; } catch { /* ignore */ }
        var result = InjectPayload.ApplyServerModZip(zipPath, _activeVersion, gamePath);
        if (!result.Ok)
            throw new InvalidOperationException(result.Message);
        ModDeployer.InvalidateReadyCache();
    }

    private static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private void Status(string s) => StatusChanged?.Invoke(s);

    private void Fail(string error)
    {
        _error = error ?? "error";
        try { _writeStream?.Dispose(); } catch { /* ignore */ }
        _writeStream = null;
        Status("Update failed: " + _error);
        Complete(UpdateSyncResult.Failed);
    }

    private void Complete(UpdateSyncResult result)
    {
        TaskCompletionSource<UpdateSyncResult>? tcs;
        CancellationTokenRegistration reg;
        CancellationTokenSource? opCts;
        lock (_gate)
        {
            tcs = _tcs;
            _tcs = null;
            _forceMod = false;
            reg = _ctReg;
            _ctReg = default;
            opCts = _opCts;
            _opCts = null;
            _callerCt = default;
        }
        // Dispose registration before CTS so the cancel callback is unregistered first.
        try { reg.Dispose(); } catch { /* ignore */ }
        try { opCts?.Dispose(); } catch { /* ignore */ }
        tcs?.TrySetResult(result);
    }
}

/// <summary>Outcome of a client/mod version sync against the server.</summary>
public enum UpdateSyncResult
{
    /// <summary>Already current, or mod applied successfully.</summary>
    Ok = 0,
    /// <summary>Download or apply failed (see status text).</summary>
    Failed = 1,
    /// <summary>Client package applied via external updater; this process is exiting.</summary>
    ClientUpdating = 2,
}
