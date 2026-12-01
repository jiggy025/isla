using Isla.Widgets.Volume;

namespace Isla.Tests;

public class VolumeMixerViewModelTests
{
    // Pretends to be Windows' audio. Like the real one, setting the master volume
    // echoes a MasterChanged event back, tagged as coming from Isla. With
    // DelayEchoes the echoes queue up and arrive later, as they do in reality.
    private sealed class FakeMixer : IAudioMixer
    {
        private readonly Queue<(float Volume, bool Muted)> pendingEchoes = new();

        public float MasterVolume { get; set; } = 0.45f;
        public bool MasterMuted { get; set; }
        public List<AppAudio> Apps { get; set; } = [];
        public List<string> Calls { get; } = [];
        public bool DelayEchoes { get; set; }

        public event EventHandler<MasterChangedEventArgs>? MasterChanged;
        public event EventHandler? AppsChanged;

        public void SetMasterVolume(float v)
        {
            Calls.Add($"master:{v:0.00}");
            MasterVolume = v;
            Echo();
        }

        public void SetMasterMuted(bool m)
        {
            Calls.Add($"mute:{m}");
            MasterMuted = m;
            Echo();
        }

        public IReadOnlyList<AppAudio> GetApps() => Apps;
        public void SetAppVolume(string id, float v) => Calls.Add($"app:{id}:{v:0.00}");
        public void SetAppMuted(string id, bool m) => Calls.Add($"appmute:{id}:{m}");

        // "From outside": e.g. the keyboard volume keys.
        public void ExternalChange(float v, bool muted = false)
        {
            MasterVolume = v;
            MasterMuted = muted;
            MasterChanged?.Invoke(this, new MasterChangedEventArgs(FromIsla: false));
        }

        /// <summary>Delivers queued echoes, each reporting the value Windows had at that moment.</summary>
        public void DeliverEchoes()
        {
            var latest = (MasterVolume, MasterMuted);
            while (pendingEchoes.TryDequeue(out var echo))
            {
                (MasterVolume, MasterMuted) = echo;
                MasterChanged?.Invoke(this, new MasterChangedEventArgs(FromIsla: true));
            }
            (MasterVolume, MasterMuted) = latest;
        }

        public void RaiseAppsChanged() => AppsChanged?.Invoke(this, EventArgs.Empty);

        private void Echo()
        {
            if (DelayEchoes)
            {
                pendingEchoes.Enqueue((MasterVolume, MasterMuted));
            }
            else
            {
                MasterChanged?.Invoke(this, new MasterChangedEventArgs(FromIsla: true));
            }
        }
    }

    private readonly FakeMixer mixer = new();
    private int peeks;

    private VolumeMixerViewModel Make()
    {
        var vm = new VolumeMixerViewModel(mixer);
        vm.PeekRequested += (_, _) => peeks++;
        return vm;
    }

    [Fact]
    public void Master_reflects_mixer_and_text()
    {
        var vm = Make();
        Assert.Equal(45, vm.MasterVolume, 3);
        Assert.Equal("45%", vm.MasterText);

        mixer.ExternalChange(0.45f, muted: true);
        Assert.Equal("Muted", vm.MasterText);
        Assert.True(vm.MasterMuted);
    }

    [Fact]
    public void External_volume_change_peeks()
    {
        var vm = Make();

        mixer.ExternalChange(0.60f);

        Assert.Equal(1, peeks);
        Assert.Equal("60%", vm.MasterText);
    }

    [Fact]
    public void Own_slider_change_does_not_peek()
    {
        var vm = Make();

        vm.MasterVolume = 30;
        vm.MasterMuted = true;

        Assert.Equal(0, peeks);
        Assert.Equal(["master:0.30", "mute:True"], mixer.Calls);
    }

    // Review fix: while dragging, Windows' echo of an EARLIER slider value arrives
    // late. It must not snap the slider back or peek.
    [Fact]
    public void Late_echoes_while_dragging_do_not_snap_back_or_peek()
    {
        mixer.DelayEchoes = true;
        var vm = Make();

        vm.MasterVolume = 30;
        vm.MasterVolume = 35;
        vm.MasterVolume = 40;
        mixer.DeliverEchoes();

        Assert.Equal(40, vm.MasterVolume, 3);
        Assert.Equal(0, peeks);
    }

    [Fact]
    public void Setting_master_pushes_to_mixer_clamped()
    {
        var vm = Make();

        vm.MasterVolume = 120;

        Assert.Equal("master:1.00", mixer.Calls.Single());
        Assert.Equal(100, vm.MasterVolume, 3);
    }

    [Fact]
    public void RefreshApps_adds_updates_and_removes_by_id_keeping_instances()
    {
        mixer.Apps = [new("s1", "Spotify", null, 0.5f, false), new("c1", "Chrome", null, 1f, false)];
        var vm = Make();
        vm.RefreshApps();
        var spotify = vm.Apps[0];

        mixer.Apps = [new("s1", "Spotify", null, 0.2f, true), new("d1", "Discord", null, 0.7f, false)];
        vm.RefreshApps();

        Assert.Equal(["Spotify", "Discord"], vm.Apps.Select(a => a.Name));
        Assert.Same(spotify, vm.Apps[0]);
        Assert.Equal(20, spotify.Volume, 3);
        Assert.True(spotify.Muted);
        Assert.Empty(mixer.Calls); // syncing from Windows doesn't write back
    }

    [Fact]
    public void App_slider_pushes_volume_and_mute()
    {
        mixer.Apps = [new("s1", "Spotify", null, 0.5f, false)];
        var vm = Make();
        vm.RefreshApps();

        vm.Apps[0].Volume = 80;
        vm.Apps[0].Muted = true;

        Assert.Equal(["app:s1:0.80", "appmute:s1:True"], mixer.Calls);
    }

    [Fact]
    public void AppsChanged_refreshes_list()
    {
        var vm = Make();
        mixer.Apps = [new("v1", "VLC", null, 1f, false)];

        mixer.RaiseAppsChanged();

        Assert.Equal("VLC", vm.Apps.Single().Name);
    }

    [Theory]
    [InlineData(null, "Microsoft Edge", "msedge", "Microsoft Edge")]
    [InlineData("@%SystemRoot%\\System32\\AudioSrv.Dll,-202", "Microsoft Edge", "msedge", "Microsoft Edge")]
    [InlineData("   ", "  Spotify  ", "Spotify", "Spotify")]
    [InlineData(null, "", "msedge", "Msedge")]
    [InlineData(null, null, "spotify", "Spotify")]
    [InlineData("VLC media player", "Other", "vlc", "VLC media player")]
    [InlineData(null, null, "", "App")]
    public void CoreAudioMixer_prefers_file_description_over_process_name(
        string? displayName,
        string? fileDescription,
        string? processName,
        string expected)
    {
        Assert.Equal(expected, CoreAudioMixer.ResolveAppName(displayName, fileDescription, processName));
    }
}
