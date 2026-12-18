using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace SmartLiveWallpaper.Services;

/// <summary>
/// Lightweight Named Pipe IPC for single-instance Settings wakeup and flicker-free live worker updates.
/// </summary>
public static class WorkerIpc
{
    public const string ControllerWakePipe = "SmartLiveWallpaper.Controller.Wake";

    public static string GetWorkerPipeName(int workerPid) => $"SmartLiveWallpaper.Worker.{workerPid}";
    public static string GetWorkerStatusPipeName(int controllerPid) => $"SmartLiveWallpaper.Status.{controllerPid}";

    public static void SignalExistingControllerToOpenSettings()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", ControllerWakePipe, PipeDirection.Out);
            client.Connect(600);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine("OPEN_SETTINGS");
        }
        catch
        {
            // Controller may be shutting down; ignore.
        }
    }

    public static void StartControllerWakeServer(CancellationToken token, Action onOpenSettings, Action onShutdown)
    {
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        ControllerWakePipe,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync(token);
                    if (string.Equals(line, "OPEN_SETTINGS", StringComparison.OrdinalIgnoreCase))
                    {
                        onOpenSettings();
                    }
                    else if (line == "SHUTDOWN")
                    {
                        onShutdown();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public static void SendWorkerCommand(int workerPid, string command)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", GetWorkerPipeName(workerPid), PipeDirection.Out);
            client.Connect(300);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(command);
        }
        catch
        {
            // Worker may have exited; controller evaluates on next tick.
        }
    }

    public static void StartWorkerStatusServer(int controllerPid, CancellationToken token, Action<string> onStatus)
    {
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        GetWorkerStatusPipeName(controllerPid),
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync(token);
                    if (!string.IsNullOrEmpty(line))
                        onStatus(line);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    SettingsStore.Log($"Worker status pipe error: {ex.Message}");
                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public static void SendWorkerStatus(int controllerPid, int workerPid, string status)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", GetWorkerStatusPipeName(controllerPid), PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine($"{workerPid}|{status}");
        }
        catch (Exception ex)
        {
            SettingsStore.Log($"Could not report worker status '{status}': {ex.Message}");
        }
    }

    public static void StartWorkerCommandServer(int workerPid, CancellationToken token, Action<string> onCommand)
    {
        var pipeName = GetWorkerPipeName(workerPid);
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        pipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync(token);
                    if (!string.IsNullOrEmpty(line))
                    {
                        onCommand(line);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }, token);
    }
}
