using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Tray;
using Wpf.Ui.Tray.Controls;

namespace MangaBinder.Jobs.Behaviors;

/// <summary>
/// <see cref="NotifyIcon"/> の左ダブルクリックで Command を実行する Behavior です。
/// 左クリックでは何も実行しません。
/// </summary>
public static class NotifyIconDoubleClickBehavior
{
	/// <summary>Command 添付プロパティです。</summary>
	public static readonly DependencyProperty CommandProperty =
		DependencyProperty.RegisterAttached(
			"Command",
			typeof(ICommand),
			typeof(NotifyIconDoubleClickBehavior),
			new PropertyMetadata(null, OnCommandChanged));

	/// <summary>Command 添付プロパティの値を取得します。</summary>
	/// <param name="obj">値を取得する対象の <see cref="DependencyObject"/>。</param>
	/// <returns>現在の Command。</returns>
	public static ICommand? GetCommand(DependencyObject obj)
		=> (ICommand?)obj.GetValue(CommandProperty);

	/// <summary>Command 添付プロパティの値を設定します。</summary>
	/// <param name="obj">値を設定する対象の <see cref="DependencyObject"/>。</param>
	/// <param name="value">設定する Command。</param>
	public static void SetCommand(DependencyObject obj, ICommand? value)
		=> obj.SetValue(CommandProperty, value);

	/// <summary>
	/// Command 変更時に LeftDoubleClick の購読を登録・解除します。
	/// </summary>
	private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
	{
		if (d is not NotifyIcon notifyIcon)
		{
			return;
		}

		notifyIcon.LeftDoubleClick -= OnLeftDoubleClick;

		if (e.NewValue is not null)
		{
			notifyIcon.LeftDoubleClick += OnLeftDoubleClick;
		}
	}

	/// <summary>
	/// 左ダブルクリック時に Command を実行します。
	/// </summary>
	private static void OnLeftDoubleClick([NotNull] NotifyIcon sender, RoutedEventArgs e)
	{
		var command = GetCommand(sender);
		if (command is not null && command.CanExecute(null))
		{
			command.Execute(null);
		}
	}
}
