using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NAudio.Wave;
using NitroBlocks.Converters;
using NitroBlocks.Nds.Emu;
using NitroBlocks.Services;

namespace NitroBlocks.Views;

/// <summary>What's connected to the emulated DS: a memory card and a microphone.</summary>
public partial class EmulatorView
{
    CardFolder? _card;
    WaveInEvent? _micIn;
    readonly float[] _heard = new float[16384];     // the last second from the PC's microphone, at 16000 Hz
    long _heardCount;
    volatile bool _micWanted;
    bool _micTold;

    /// <summary>Before a game starts: what it can use is there.</summary>
    string? Connect(NdsMachine m, byte[] rom)
    {
        _card = null;
        string? problem = null;
        m.DsiMode = NdsMachine.WantsDsi(rom);
        if (m.DsiMode) m.DsiChipReady = true;
        if (AppSettings.Current.CardIn && (!AppSettings.ReadOnly || AppSettings.IsElsewhere) && CardFolder.Wants(rom))
        {
            try { _card = new CardFolder(CardFolder.For(Math.Max(1, _player)), rom); m.Card = _card.Card; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = "This game has no memory card: " + ex.Message; }
        }
        // A game with 3D models in its file needs a card for them, even when there's no other one.
        if (_card == null && CardFolder.HasModels(rom)) { _card = new CardFolder(null, rom); m.Card = _card.Card; }
        m.Argv = _card != null && CardFolder.HasModels(rom) ? "sd:/" + CardFolder.GamePath : null;
        m.Mic = Hear;
        _micTold = false;
        return problem;
    }

    /// <summary>After every picture, on the game's thread.</summary>
    void ExtrasFrame(NdsMachine m)
    {
        _card?.Frame();
        bool wants = m.MicOn && m.FrameCount - m.MicUsed < 120;
        if (wants == _micWanted) return;
        _micWanted = wants;
        Dispatcher.BeginInvoke(SwitchMic);
    }

    void Disconnect()
    {
        _card?.Save();
        _card = null;
        _micWanted = false;
        SwitchMic();
    }

    // ---------------------------------------------------------------- the microphone

    /// <summary>The PC's microphone is only on while a game listens, and only if it's allowed to.</summary>
    void SwitchMic()
    {
        bool on = _micWanted && _m != null && AppSettings.Current.EmulatorMic && !AppSettings.ReadOnly;
        if (!on)
        {
            var w = _micIn;
            _micIn = null;
            if (w == null) return;
            try { w.StopRecording(); } catch (Exception) { }
            w.Dispose();
            Array.Clear(_heard);
            return;
        }
        if (_micIn != null) return;
        try
        {
            var w = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 20 };
            w.DataAvailable += (_, e) =>
            {
                long n = _heardCount;
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2) _heard[n++ & 16383] = BitConverter.ToInt16(e.Buffer, i) / 32768f;
                Interlocked.Exchange(ref _heardCount, n);
            };
            w.StartRecording();
            _micIn = w;
            if (!_micTold) Message.Text = "This game listens to your PC's microphone while it uses it. The button with the memory card can switch that off.";
        }
        catch (Exception)
        {
            if (!_micTold) Message.Text = "This game wants to listen, but no microphone works on this PC.";
        }
        _micTold = true;
    }

    long _listenedAt;
    double _listenTime;

    /// <summary>What the DS hears now. It stays a little behind the PC's microphone, so there's always something to take.</summary>
    double Hear(double seconds)
    {
        long have = Interlocked.Read(ref _heardCount);
        if (_micIn == null || have < 2000) return 0;
        double step = (seconds - _listenTime) * 16000;
        _listenTime = seconds;
        if (step < 0 || step > 4000) step = 0;
        _hearing += step;
        if (_hearing > have - 10 || _hearing < have - 6000) _hearing = have - 1600;
        _listenedAt = (long)_hearing;
        double part = _hearing - _listenedAt, a = _heard[_listenedAt & 16383], b = _heard[(_listenedAt + 1) & 16383];
        return Math.Clamp((a + (b - a) * part) * 2, -1, 1);
    }
    double _hearing;

    // ---------------------------------------------------------------- the button

    void Plug_Click(object sender, RoutedEventArgs e) => PlugMenu((UIElement)sender).IsOpen = true;

    internal ContextMenu PlugMenu(UIElement at)
    {
        var s = AppSettings.Current;
        var m = new ContextMenu { PlacementTarget = at, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        MenuItem Add(string text, Action act, bool? on = null, string? tip = null)
        {
            var i = new MenuItem { Header = text, IsChecked = on == true, ToolTip = tip };
            i.Click += (_, _) => { act(); AppSettings.Current.Save(); };
            m.Items.Add(i);
            return i;
        }
        Add("Open the memory card folder", () =>
        {
            try { Process.Start(new ProcessStartInfo(CardFolder.For(Math.Max(1, _player))) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Message.Text = "Couldn't open the folder: " + ex.Message; }
        }, null, "Games see this folder as their memory card. Put books and pictures in before the game starts, and find what games saved here.");
        Add("Memory card is in the slot", () => { s.CardIn = !s.CardIn; if (_m != null) Message.Text = "Restart the game to " + (s.CardIn ? "put the card in." : "take the card out."); }, s.CardIn);
        m.Items.Add(new Separator());
        Add("Games may use this PC's microphone", () => { s.EmulatorMic = !s.EmulatorMic; SwitchMic(); }, s.EmulatorMic, "It's only on while a game with microphone blocks listens.");
        return m;
    }
}
