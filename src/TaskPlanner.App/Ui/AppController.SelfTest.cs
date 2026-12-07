using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.App.Auth;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Safety;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Storage;
using TaskPlanner.Infrastructure.Sync;

namespace TaskPlanner.App.Ui
{
    /// <summary>
    /// What the automated test run (v0.3.3, "--self-test") reads from the controller. It drives the same public methods as
    /// the window's buttons; these members only let it see the results. Nothing here writes or skips a safety rule.
    /// </summary>
    internal sealed partial class AppController
    {
        internal (int Created, int Moved, int Deleted) SessionWrites => (_sessionCreated, _sessionMoved, _sessionDeleted);

        internal int SessionRenamed => _sessionRenamed;

        internal AppPaths Paths => _paths;

        internal SyncOutcome? LastOutcome => _lastOutcome;

        internal DateTime? LastReadUtc => _lastReadUtc;

        internal BindingStatus BindingNow => _binding?.Status ?? BindingStatus.NotBound;

        internal bool AuthStoppedNow => _authStopped;

        internal string StatusTextNow => _vm.StatusText;

        internal bool CanCreateTestNow => _vm.CanCreateTest;

        internal IReadOnlyCollection<string> MeetingTitlesInMemory => _titles.Values.ToList();

        internal IReadOnlyList<BookedBlock> BookedNow => _tasks.Booked.ToList();

        internal WriteTestState WriteTestNow => CopyOf(_settings.WriteTest ?? new WriteTestState());

        internal AppSettings SettingsNow => _settings;

        internal IReadOnlyCollection<string> SensitiveNow => _sensitive.Snapshot();

        /// <summary>Runs read-only checks with this controller's reader and writer, signed in silently, between syncs.</summary>
        internal async Task<T> WithGraphAsync<T>(Func<GraphReader, GraphWriter, Task<T>> work, T whenSignedOut)
        {
            await _gate.WaitAsync();
            try
            {
                var signIn = await SignIn.SignInAsync(false, CancellationToken.None);
                if (signIn.Status != SignInStatus.SignedIn)
                {
                    return whenSignedOut;
                }

                return await work(Reader(), Writer());
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
