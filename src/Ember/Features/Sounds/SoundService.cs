using System.Collections.Specialized;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Sounds;

public enum UiSound { Click, TabOpen, TabClose, Key }

/// <summary>
/// Short UI sounds synthesized in code (no audio assets). Volume is baked into the samples because
/// SoundPlayer has no volume control, so the clips are rebuilt when the volume changes.
/// </summary>
public static class SoundService
{
    private const int Rate = 44100;
    private const string KeyMessage = "ember:key";

    // Posts once per trusted keystroke in editable fields. Carries no key data.
    private const string TypingScript = """
        (() => {
          if (window.__emberTyping) return;
          window.__emberTyping = true;
          addEventListener('keydown', e => {
            if (!e.isTrusted || e.repeat || e.ctrlKey || e.metaKey) return;
            const t = e.composedPath()[0];
            if (t && (t.isContentEditable || t.tagName === 'INPUT' || t.tagName === 'TEXTAREA'))
              window.chrome?.webview?.postMessage('ember:key');
          }, true);
        })();
        """;

    private static readonly Dictionary<UiSound, SoundPlayer> Players = new();
    private static readonly Dictionary<CoreWebView2, string> Scripts = new();
    private static bool _handlersRegistered;
    private static int _builtVolume = -1;
    private static long _lastKeyTick;
    private static long _hushUntil;

    /// <summary>Called once per window.</summary>
    public static void Initialize(IBrowserHost host)
    {
        // Stay silent while the window's session is being restored.
        var live = false;
        host.Window.Dispatcher.BeginInvoke(() => live = true, DispatcherPriority.ApplicationIdle);
        host.Tabs.Tabs.CollectionChanged += (_, e) => OnTabsChanged(e, live);

        // Class handlers cover every window, so they are registered only once.
        if (_handlersRegistered) return;
        _handlersRegistered = true;
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler(OnClick));
        EventManager.RegisterClassHandler(typeof(TextBoxBase), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKeyDown));
        EventManager.RegisterClassHandler(typeof(PasswordBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKeyDown));
    }

    /// <summary>No sounds for a moment (the panic button must not announce itself).</summary>
    public static void Hush() => _hushUntil = Environment.TickCount64 + 1500;

    public static void Play(UiSound sound)
    {
        var s = EmberSettings.Current;
        if (Environment.TickCount64 < _hushUntil) return;
        if (sound == UiSound.Key ? !s.TypingSoundsEnabled : !s.UiSoundsEnabled) return;
        PlayAlways(sound);
    }

    /// <summary>Plays regardless of the toggles (used by the settings preview).</summary>
    public static void PlayAlways(UiSound sound)
    {
        var s = EmberSettings.Current;
        if (s.SoundVolume <= 0) return;
        if (_builtVolume != s.SoundVolume) Rebuild(s.SoundVolume);
        try
        {
            Players[sound].Play();
        }
        catch (InvalidOperationException)
        {
            // No usable audio device; sounds are optional.
        }
    }

    /// <summary>Typing sounds inside web pages need a tiny script in each tab.</summary>
    public static void AttachTab(IBrowserHost host, BrowserTab tab)
    {
        if (tab.Core is not { } core) return;
        core.WebMessageReceived += (_, e) =>
        {
            if (!host.Settings.TypingSoundsEnabled) return;
            // Pages can forge this; the only effect is a rate-limited click sound.
            string? text;
            try
            {
                text = e.TryGetWebMessageAsString();
            }
            catch (ArgumentException)
            {
                return; // not a string message
            }
            if (text == KeyMessage) PlayKey();
        };
        if (host.Settings.TypingSoundsEnabled) _ = AddScriptAsync(core);
    }

    /// <summary>Call after the typing-sound toggle changes so open tabs pick it up.</summary>
    public static void RefreshTypingScripts()
    {
        var enabled = EmberSettings.Current.TypingSoundsEnabled;
        foreach (var (_, tab) in FeatureHosts.Tabs)
        {
            if (tab.Core is not { } core) continue;
            if (enabled)
            {
                _ = AddScriptAsync(core);
            }
            else if (Scripts.Remove(core, out var id))
            {
                core.RemoveScriptToExecuteOnDocumentCreated(id);
            }
        }
    }

    private static async Task AddScriptAsync(CoreWebView2 core)
    {
        if (Scripts.ContainsKey(core)) return;
        Scripts[core] = ""; // reserve so concurrent calls don't double-register
        try
        {
            Scripts[core] = await core.AddScriptToExecuteOnDocumentCreatedAsync(TypingScript);
            await core.ExecuteScriptAsync(TypingScript);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Scripts.Remove(core); // the tab was closed or unloaded meanwhile
        }
    }

    private static void PlayKey()
    {
        var now = Environment.TickCount64;
        if (now - _lastKeyTick < 35) return;
        _lastKeyTick = now;
        Play(UiSound.Key);
    }

    private static void OnTabsChanged(NotifyCollectionChangedEventArgs e, bool live)
    {
        if (e.Action == NotifyCollectionChangedAction.Remove)
        {
            // Drop references to disposed WebViews.
            var alive = FeatureHosts.Tabs.Select(x => x.Tab.View?.CoreWebView2).ToHashSet();
            foreach (var core in Scripts.Keys.Where(c => !alive.Contains(c)).ToList()) Scripts.Remove(core);
        }
        if (!live) return;
        // Unloaded tabs arrive in bulk (session restore, tab import): no sound for those.
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            if (e.NewItems?[0] is not BrowserTab { IsDiscarded: true }) Play(UiSound.TabOpen);
        }
        else if (e.Action == NotifyCollectionChangedAction.Remove) Play(UiSound.TabClose);
    }

    private static void OnClick(object sender, RoutedEventArgs e) => Play(UiSound.Click);

    private static void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (!e.IsRepeat && (Keyboard.Modifiers & ModifierKeys.Control) == 0) PlayKey();
    }

    private static void Rebuild(int volume)
    {
        var gain = Math.Clamp(volume, 0, 100) / 100.0;
        foreach (var player in Players.Values) player.Dispose();
        Players[UiSound.Click] = Make(Synth(0.045, 1900, 1200, 0.35 * gain, noise: 0.15));
        Players[UiSound.TabOpen] = Make(Synth(0.12, 420, 920, 0.45 * gain, noise: 0));
        Players[UiSound.TabClose] = Make(Synth(0.12, 760, 260, 0.45 * gain, noise: 0));
        Players[UiSound.Key] = Make(Synth(0.025, 900, 500, 0.25 * gain, noise: 0.7));
        _builtVolume = volume;
    }

    private static SoundPlayer Make(short[] samples)
    {
        var player = new SoundPlayer(new MemoryStream(Wav(samples)));
        player.Load();
        return player;
    }

    /// <summary>A frequency sweep with an exponential decay, optionally mixed with noise.</summary>
    private static short[] Synth(double seconds, double fromHz, double toHz, double gain, double noise)
    {
        var count = (int)(Rate * seconds);
        var samples = new short[count];
        var random = new Random(7);
        double phase = 0;
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)count;
            phase += 2 * Math.PI * (fromHz + (toHz - fromHz) * t) / Rate;
            var attack = Math.Min(1, i / (Rate * 0.002));
            var envelope = attack * Math.Exp(-5 * t) * (1 - t);
            var value = Math.Sin(phase) * (1 - noise) + (random.NextDouble() * 2 - 1) * noise;
            samples[i] = (short)(value * envelope * gain * short.MaxValue);
        }
        return samples;
    }

    private static byte[] Wav(short[] samples)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        var dataBytes = samples.Length * 2;
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);        // PCM
        w.Write((short)1);        // mono
        w.Write(Rate);
        w.Write(Rate * 2);        // bytes per second
        w.Write((short)2);        // block align
        w.Write((short)16);       // bits per sample
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (var sample in samples) w.Write(sample);
        w.Flush();
        return stream.ToArray();
    }
}
