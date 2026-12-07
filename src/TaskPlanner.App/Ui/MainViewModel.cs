using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace TaskPlanner.App.Ui
{
    internal abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    internal enum BannerAction
    {
        None,
        Setup,
        SignIn,
        SignInOrBrowser,
        Rebind,
    }

    internal sealed class MainViewModel : Observable
    {
        private string _statusText = "Starting";
        private string _statusKind = "busy";
        private string _bannerText = "";
        private BannerAction _bannerAction;
        private string _readSummary = "Not read yet.";
        private string _accountText = "Not signed in";
        private string _signInMethodText = "-";
        private string _bindingText = "-";
        private bool _startAtSignIn;
        private bool _isWorking;
        private string _todayHeading = "Today";
        private bool _todayIsToday = true;
        private string _todaySummary = "";
        private string _todayEmptyText = "Waiting for the first complete calendar read.";
        private string _tasksEmptyText = "";
        private string _weekHeading = "Week";
        private string _weekNavText = "This week";
        private string _weekNote = "";
        private string _previewText = "Preview only: nothing is written to Outlook";
        private string _pauseText = "Pause";
        private bool _bookingOn;
        private bool _canBook;
        private string _bookingHint = "";
        private bool _canCreateTest;
        private bool _canMoveTest;
        private bool _canDeleteTest;
        private bool _canResetTest;
        private string _writeTestStepText = "Not run";
        private string _writeTestMessage = "";
        private bool _writeTestOk;
        private string _removalMessage = "";
        private string _blockLegendText = "Task block (planned, not in Outlook)";
        private string _todayFootnote = "";

        public ObservableCollection<KeyValuePair<string, string>> AboutRows { get; } = new ObservableCollection<KeyValuePair<string, string>>();

        public ObservableCollection<TodayRowView> TodayRows { get; } = new ObservableCollection<TodayRowView>();

        public ObservableCollection<SideCardView> SideCards { get; } = new ObservableCollection<SideCardView>();

        public ObservableCollection<TaskRowView> TaskRows { get; } = new ObservableCollection<TaskRowView>();

        public string TodayHeading { get => _todayHeading; set => Set(ref _todayHeading, value); }

        /// <summary>Today shows today (not another day): the "Today" button is then not needed.</summary>
        public bool TodayIsToday
        {
            get => _todayIsToday;
            set
            {
                Set(ref _todayIsToday, value);
                Raise(nameof(TodayIsOtherDay));
            }
        }

        public bool TodayIsOtherDay => !_todayIsToday;

        public string TodaySummary { get => _todaySummary; set => Set(ref _todaySummary, value); }

        public string TodayEmptyText
        {
            get => _todayEmptyText;
            set
            {
                Set(ref _todayEmptyText, value);
                Raise(nameof(TodayEmptyVisibility));
            }
        }

        public Visibility TodayEmptyVisibility => string.IsNullOrEmpty(_todayEmptyText) ? Visibility.Collapsed : Visibility.Visible;

        public string TasksEmptyText
        {
            get => _tasksEmptyText;
            set
            {
                Set(ref _tasksEmptyText, value);
                Raise(nameof(TasksEmptyVisibility));
            }
        }

        public Visibility TasksEmptyVisibility => string.IsNullOrEmpty(_tasksEmptyText) ? Visibility.Collapsed : Visibility.Visible;

        public string WeekHeading { get => _weekHeading; set => Set(ref _weekHeading, value); }

        public string WeekNavText { get => _weekNavText; set => Set(ref _weekNavText, value); }

        public string WeekNote { get => _weekNote; set => Set(ref _weekNote, value); }

        public string PreviewText { get => _previewText; set => Set(ref _previewText, value); }

        public string PauseText { get => _pauseText; set => Set(ref _pauseText, value); }

        public bool BookingOn { get => _bookingOn; set => Set(ref _bookingOn, value); }

        public bool CanBook { get => _canBook; set => Set(ref _canBook, value); }

        public string BookingHint { get => _bookingHint; set => Set(ref _bookingHint, value); }

        public bool CanCreateTest { get => _canCreateTest; set => Set(ref _canCreateTest, value); }

        public bool CanMoveTest { get => _canMoveTest; set => Set(ref _canMoveTest, value); }

        public bool CanDeleteTest { get => _canDeleteTest; set => Set(ref _canDeleteTest, value); }

        public bool CanResetTest { get => _canResetTest; set => Set(ref _canResetTest, value); }

        public string WriteTestStepText { get => _writeTestStepText; set => Set(ref _writeTestStepText, value); }

        /// <summary>The last write-test step's message, and whether it succeeded (colours the text).</summary>
        public string WriteTestMessage { get => _writeTestMessage; set => Set(ref _writeTestMessage, value); }

        public bool WriteTestOk { get => _writeTestOk; set => Set(ref _writeTestOk, value); }

        public string RemovalMessage { get => _removalMessage; set => Set(ref _removalMessage, value); }

        public string BlockLegendText { get => _blockLegendText; set => Set(ref _blockLegendText, value); }

        public string TodayFootnote { get => _todayFootnote; set => Set(ref _todayFootnote, value); }

        public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

        /// <summary>ok, busy or warn.</summary>
        public string StatusKind { get => _statusKind; set => Set(ref _statusKind, value); }

        public string BannerText
        {
            get => _bannerText;
            set
            {
                Set(ref _bannerText, value);
                Raise(nameof(BannerVisibility));
            }
        }

        public BannerAction BannerAction
        {
            get => _bannerAction;
            set
            {
                Set(ref _bannerAction, value);
                Raise(nameof(SetupButtonVisibility));
                Raise(nameof(SignInButtonVisibility));
                Raise(nameof(BrowserButtonVisibility));
                Raise(nameof(RebindButtonVisibility));
            }
        }

        public Visibility BannerVisibility => string.IsNullOrEmpty(_bannerText) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility SetupButtonVisibility => Show(_bannerAction == BannerAction.Setup);
        public Visibility SignInButtonVisibility => Show(_bannerAction == BannerAction.SignIn || _bannerAction == BannerAction.SignInOrBrowser);
        public Visibility BrowserButtonVisibility => Show(_bannerAction == BannerAction.SignInOrBrowser);
        public Visibility RebindButtonVisibility => Show(_bannerAction == BannerAction.Rebind);

        public string ReadSummary { get => _readSummary; set => Set(ref _readSummary, value); }
        public string AccountText { get => _accountText; set => Set(ref _accountText, value); }
        public string SignInMethodText { get => _signInMethodText; set => Set(ref _signInMethodText, value); }
        public string BindingText { get => _bindingText; set => Set(ref _bindingText, value); }

        public bool IsWorking
        {
            get => _isWorking;
            set
            {
                Set(ref _isWorking, value);
                Raise(nameof(CanSync));
            }
        }

        public bool CanSync => !_isWorking;

        /// <summary>Two-way bound to the Settings check box; the window saves it through the controller.</summary>
        public bool StartAtSignIn { get => _startAtSignIn; set => Set(ref _startAtSignIn, value); }

        public void SetBanner(string text, BannerAction action)
        {
            BannerText = text;
            BannerAction = action;
        }

        public void ClearBanner() => SetBanner(string.Empty, BannerAction.None);

        private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
