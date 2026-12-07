using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;

namespace TaskPlanner.Infrastructure.Storage
{
    public interface IVersionedData
    {
        int FormatVersion { get; set; }
    }

    /// <summary>settings.json (SPEC section 4). Identifiers only; no secrets, no tokens.</summary>
    public sealed class AppSettings : IVersionedData
    {
        public int FormatVersion { get; set; } = JsonFileStore.CurrentFormatVersion;

        /// <summary>Directory (tenant) ID, typed in at first run.</summary>
        public string? TenantId { get; set; }

        /// <summary>Application (client) ID, typed in at first run.</summary>
        public string? ClientId { get; set; }

        /// <summary>Windows time zone ID. America/New_York by default (SPEC section 9).</summary>
        public string TimeZoneId { get; set; } = "Eastern Standard Time";

        /// <summary>HKCU Run entry; off by default (SPEC section 14).</summary>
        public bool StartAtSignIn { get; set; }

        /// <summary>One global theme setting (SPEC section 9): "matchWindows" (default), light, dark, midnight or warm (M3).</summary>
        public string Theme { get; set; } = "matchWindows";

        /// <summary>Tenant, user object ID and primary calendar ID recorded at first sign-in (SPEC section 6).</summary>
        public AccountBinding? Binding { get; set; }

        /// <summary>Work schedule and planning rules (SPEC section 9), edited in Settings. Defaults when absent (v0.1 files).</summary>
        public PlanningRules Rules { get; set; } = new PlanningRules();

        /// <summary>Settings › Changes to Outlook: true = "Book task time in Outlook". Only after the write test passed (M2).</summary>
        public bool BookingEnabled { get; set; }

        /// <summary>Pause in the header (C10): no writes of any kind until resumed. Survives a restart.</summary>
        public bool Paused { get; set; }

        /// <summary>C11: a 401 or 403 stopped writes. Cleared only when the user signs in again by hand. Survives a restart.</summary>
        public bool WritesStoppedByAuth { get; set; }

        /// <summary>The write test's progress and result (SPEC section 8).</summary>
        public Sync.WriteTestState WriteTest { get; set; } = new Sync.WriteTestState();

        /// <summary>Main window width in device-independent pixels, saved when the window is hidden or the app exits. Null: default size.</summary>
        public double? WindowWidth { get; set; }

        /// <summary>Main window height, as <see cref="WindowWidth"/>.</summary>
        public double? WindowHeight { get; set; }

        /// <summary>The main window was maximized when last hidden.</summary>
        public bool WindowMaximized { get; set; }

        /// <summary>Main window's left edge, in device-independent pixels, kept with its size (v0.3.2). Null: centred.</summary>
        public double? WindowLeft { get; set; }

        /// <summary>Main window's top edge, as <see cref="WindowLeft"/>.</summary>
        public double? WindowTop { get; set; }

        /// <summary>Local date of the last morning review (M3): the prompt comes once per work day.</summary>
        public System.DateTime? LastMorningReviewDate { get; set; }
    }
}
