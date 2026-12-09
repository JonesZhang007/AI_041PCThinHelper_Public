using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCThinHelper.Core.Monitoring;
using PCThinHelper.ViewModels;

namespace PCThinHelper;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = App.ViewModel;
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged += VmOnPropertyChanged;
            ApplyBusyCursor(vm.IsScanning);
        }
    }

    private void VmOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsScanning) && sender is MainViewModel vm)
        {
            ApplyBusyCursor(vm.IsScanning);
        }
    }

    private static void ApplyBusyCursor(bool busy) =>
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;

    protected override void OnClosed(EventArgs e)
    {
        Mouse.OverrideCursor = null;
        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged -= VmOnPropertyChanged;
        }

        base.OnClosed(e);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not MainViewModel vm)
        {
            return;
        }

        if (vm.ConfirmStage is "Confirm1" or "Confirm2" or "Executing")
        {
            vm.CancelConfirmCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void Folder_OnClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border border &&
            border.Tag is string path &&
            DataContext is MainViewModel vm)
        {
            vm.DrillIntoCommand.Execute(path);
        }
    }

    /// <summary>右键打开菜单前，把实际点中的那一行设为当前进程，避免菜单命令作用到旧选中项。</summary>
    private void ProcessList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not ListView list || DataContext is not MainViewModel vm)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        var row = source is null
            ? null
            : ItemsControl.ContainerFromElement(list, source) as ListViewItem;
        if (row?.DataContext is ProcessInfo process)
        {
            vm.SelectedProcess = process;
        }
        else
        {
            // 右键点在没有数据行位置时不弹菜单，避免命令作用到上一次选中的进程。
            e.Handled = true;
        }
    }

    private void Denominator_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox combo &&
            combo.SelectedValue is string denominator &&
            DataContext is MainViewModel vm)
        {
            vm.SwitchDenominatorCommand.Execute(denominator);
        }
    }
}
