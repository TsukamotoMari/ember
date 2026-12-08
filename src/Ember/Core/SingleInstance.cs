using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace Ember.Core;

/// <summary>
/// One Ember process per data folder. A second launch (e.g. clicking a link in another app) hands its
/// request to the running instance over a named pipe and exits. The pipe is CurrentUserOnly, and the
/// payload is treated as untrusted input: one short line, interpreted like address-bar text.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string PrivateFlag = "--private";
    private const int MaxMessageBytes = 8 * 1024;

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    /// <summary>Returns the owner for the first instance, or null after forwarding <paramref name="args"/> to it.</summary>
    public static SingleInstance? TryAcquire(string[] args)
    {
        // Key by data folder so EMBER_HOME test/dev copies don't collide with the real browser.
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Paths.Root.ToLowerInvariant())))[..16];
        var name = $"Ember-{Environment.UserName}-{key}";
        var mutex = new Mutex(initiallyOwned: true, @"Local\" + name, out var createdNew);
        if (createdNew) return new SingleInstance(mutex, name);

        mutex.Dispose();
        if (Forward(name, string.Join('\n', args))) return null;
        // The running instance didn't answer (hung or still starting): run standalone rather than drop the link.
        Log.Warn("Single instance: forward failed, starting a second instance");
        return new SingleInstance(new Mutex(false), name + "-standalone");
    }

    private static bool Forward(string pipeName, string message)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            var bytes = Encoding.UTF8.GetBytes(message);
            client.Write(bytes, 0, Math.Min(bytes.Length, MaxMessageBytes));
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Listens for forwarded launches; <paramref name="onArgs"/> runs on a background thread.</summary>
    public void Listen(Action<string[]> onArgs) => _ = Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token);
                var buffer = new byte[MaxMessageBytes];
                int total = 0, read;
                while (total < buffer.Length && (read = await server.ReadAsync(buffer.AsMemory(total), _stop.Token)) > 0)
                    total += read;
                var args = Encoding.UTF8.GetString(buffer, 0, total)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                onArgs(args);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException ex)
            {
                Log.Warn("Single instance pipe error", ex);
            }
        }
    });

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned (standalone fallback).
        }
        _mutex.Dispose();
    }
}
