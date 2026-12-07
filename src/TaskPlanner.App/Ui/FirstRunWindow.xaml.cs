using System.Windows;
using TaskPlanner.Core.Setup;

namespace TaskPlanner.App.Ui
{
    /// <summary>First-run screen: tenant ID and client ID typed in, never compiled in (SPEC section 6).</summary>
    public partial class FirstRunWindow : Window
    {
        public FirstRunWindow(string? tenantId, string? clientId)
        {
            InitializeComponent();
            TenantBox.Text = tenantId ?? string.Empty;
            ClientBox.Text = clientId ?? string.Empty;
            Loaded += (s, e) => TenantBox.Focus();
        }

        public string TenantId { get; private set; } = string.Empty;

        public string ClientId { get; private set; } = string.Empty;

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var tenant = SetupValidation.ValidateTenantId(TenantBox.Text);
            var client = SetupValidation.ValidateClientId(ClientBox.Text);
            Show(TenantError, tenant.Error);
            Show(ClientError, client.Error);
            if (!tenant.IsValid || !client.IsValid)
            {
                return;
            }

            TenantId = tenant.Normalized!;
            ClientId = client.Normalized!;
            DialogResult = true;
        }

        private static void Show(System.Windows.Controls.TextBlock target, string? error)
        {
            target.Text = error ?? string.Empty;
            target.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
