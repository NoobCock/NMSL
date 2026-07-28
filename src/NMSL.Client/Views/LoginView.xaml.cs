using System.Windows;
using System.Windows.Controls;
using NMSL.Client.ViewModels;

namespace NMSL.Client.Views;

public partial class LoginView : UserControl
{
    private bool _suppressPasswordSync;

    public LoginView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
            vm.NotifyViewReady();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is LoginViewModel oldVm)
            oldVm.PrefillPassword -= OnPrefillPassword;
        if (e.NewValue is LoginViewModel newVm)
        {
            newVm.PrefillPassword += OnPrefillPassword;
            // If password already set before view bound, apply once.
            if (!string.IsNullOrEmpty(newVm.Password))
                OnPrefillPassword(newVm.Password);
        }
    }

    private void OnPrefillPassword(string password)
    {
        _suppressPasswordSync = true;
        try
        {
            PasswordInput.Password = password ?? "";
        }
        finally
        {
            _suppressPasswordSync = false;
        }
        if (DataContext is LoginViewModel vm)
            vm.Password = password ?? "";
    }

    /// <summary>PasswordBox has no bindable Password property; push it into the VM by hand.</summary>
    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressPasswordSync)
            return;
        if (DataContext is LoginViewModel vm && sender is PasswordBox box)
            vm.Password = box.Password;
    }
}
