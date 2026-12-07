using Modbot.Companion.App.Listening;
using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>What Check my setup tries, answered by the running client.</summary>
internal sealed partial class CompanionHost
{
    private sealed class LiveSetupDevices(CompanionHost host) : ISetupDevices
    {
        private readonly RecorderClipSource _recorded = new(() => host._recorder);

        public IReadOnlyList<Microphone> Microphones() => PhraseListening.Microphones();

        public Task<bool> MicrophoneHearsAsync(string? microphoneId, CancellationToken ct)
            => PhraseListening.HearsAsync(microphoneId, ct);

        public OverlayStatus Overlay() => host.DescribeOverlay();

        public bool ClipRecorded => _recorded.Spans().Any(s => s.Length >= ClipTest.NeedsRecorded);

        public bool RealClipBusy => host._clipSender?.IsBusy == true;

        public async Task<SetupClipAnswer> TestClipAsync()
        {
            if (host._clipTest is not { } test)
                return new SetupClipAnswer(false, "Clips could not be set up");

            // A real clip that started since the check looked: nothing ran, so an earlier pass is not the answer.
            if (!await test.RunAsync(host._clipTestStop.Token))
                return new SetupClipAnswer(false, ClipTest.StoppedForRealClip);

            return new SetupClipAnswer(test.Passed, test.Failure);
        }

        public IReadOnlyList<SetupServer> Servers() => host._state?.Connections
            .Select(c => new SetupServer(c.Pairing, c.Pairing.ManagedGroupName ?? c.Pairing.BaseUri.Host, c.IsPaused))
            .ToList() ?? [];

        public Task<SetupSiteAnswer> AskSiteAsync(ServerPairing pairing, CancellationToken ct)
            => host._http is { } http
                ? SetupSiteProbe.AskAsync(http, pairing, ct)
                : Task.FromResult(SetupSiteAnswer.NoNetwork);
    }
}
