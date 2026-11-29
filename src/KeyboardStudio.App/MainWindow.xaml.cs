using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using KeyboardStudio.App.ViewModels;

namespace KeyboardStudio.App.ViewModels
{
    /// <summary>Limits dialog height to the window height minus a margin.</summary>
    public sealed class DialogHeightConverter : IValueConverter
    {
        public static readonly DialogHeightConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is double h ? Math.Max(200, h - 64) : double.PositiveInfinity;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}

namespace KeyboardStudio.App
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;

        public MainWindow(MainViewModel vm)
        {
            _vm = vm;
            DataContext = vm;
            InitializeComponent();
            vm.Dialogs.PropertyChanged += OnDialogChanged;
            SizeChanged += (_, _) => UpdateResponsiveLayout();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void OnDialogChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(Services.DialogService.Current) || _vm.Dialogs.Current is null) return;
            // Move focus into the dialog once it is rendered.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                DialogCard.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            });
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _vm.Dialogs.IsOpen)
            {
                _vm.Dialogs.Close(false);
                e.Handled = true;
            }
        }

        private void UpdateResponsiveLayout()
        {
            // Narrow windows get a slimmer sidebar.
            SidebarColumn.Width = new GridLength(ActualWidth < 1100 ? 220 : 264);
        }
    }
}
