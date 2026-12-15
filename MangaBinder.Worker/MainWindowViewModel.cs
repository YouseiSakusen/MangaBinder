using System.ComponentModel;
using System.Windows;
using HalationGhost.Wpf.Ui;
using HalationGhost.Wpf.Ui.Navigation;
using Microsoft.Extensions.DependencyInjection;
using ObservableCollections;
using R3;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;
using MangaBinder.Jobs.Settings;

namespace MangaBinder.Jobs;

/// <summary>
/// メインウィンドウの ViewModel です。
/// </summary>
public class MainWindowViewModel : ElfWindowViewModel, IWindowClosingAware
{
	/// <summary>DI コンテナのサービスプロバイダー。ViewModel 解決に使用します。</summary>
	private readonly IServiceProvider serviceProvider;

	/// <summary>アプリケーションの終了要求を管理するオブジェクト。</summary>
	private readonly WorkerLifetime workerLifetime;

	/// <summary>
	/// アプリケーションタイトルを表す読み取り専用リアクティブプロパティです。
	/// </summary>
	public ReadOnlyReactiveProperty<string> ApplicationTitle { get; }

	/// <summary>
	/// ナビゲーションメニューのアイテムコレクションです。
	/// </summary>
	public NotifyCollectionChangedSynchronizedViewList<NavigationViewItem> MenuItems { get; }

	/// <summary>
	/// ナビゲーションフッターのアイテムコレクションです。
	/// </summary>
	public NotifyCollectionChangedSynchronizedViewList<NavigationViewItem> FooterMenuItems { get; }

	/// <summary>
	/// <see cref="MainWindowViewModel"/> の新しいインスタンスを初期化します。
	/// </summary>
	/// <param name="navigationService">ナビゲーションサービス。</param>
	/// <param name="snackbarService">スナックバーサービス。</param>
	/// <param name="contentDialogService">コンテントダイアログサービス。</param>
	/// <param name="navigationViewPageProvider">ページプロバイダーサービス。</param>
	/// <param name="serviceProvider">DI コンテナのサービスプロバイダー。</param>
	/// <param name="workerLifetime">アプリケーションの終了要求を管理するオブジェクト。</param>
	public MainWindowViewModel(
		INavigationService navigationService,
		ISnackbarService snackbarService,
		IContentDialogService contentDialogService,
		INavigationViewPageProvider navigationViewPageProvider,
		IServiceProvider serviceProvider,
		WorkerLifetime workerLifetime)
		: base(
			navigationService,
			snackbarService,
			contentDialogService,
			navigationViewPageProvider,
			"MangaBinder",
			"worker-window-placement.json")
	{
		this.serviceProvider = serviceProvider;
		this.workerLifetime = workerLifetime;

		const string title = "MangaBinder Worker";
		this.ApplicationTitle = Observable.Return(title)
			.ToReadOnlyReactiveProperty(title)
			.AddTo(ref this.disposableBag);

		this.MenuItems = new ObservableList<NavigationViewItem>
		{
			new NavigationViewItem
			{
				Content = "Home",
				Icon = new SymbolIcon { Symbol = SymbolRegular.Home24 },
				FontSize = 24,
				TargetPageType = typeof(HomePage),
			},
		}
		.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
		.AddTo(ref this.disposableBag);

		this.FooterMenuItems = new ObservableList<NavigationViewItem>
		{
			new NavigationViewItem
			{
				Content = "設定",
				Icon = new SymbolIcon { Symbol = SymbolRegular.Wrench24 },
				FontSize = 24,
				TargetPageType = typeof(SettingsPage),
				Margin = new Thickness(0, 0, 0, 16),
			},
		}
		.ToNotifyCollectionChanged(SynchronizationContextCollectionEventDispatcher.Current)
		.AddTo(ref this.disposableBag);
	}

	/// <inheritdoc/>
	protected override void OnWindowLoaded(object sender, RoutedEventArgs e)
	{
		Application.Current.Dispatcher.BeginInvoke(() =>
		{
			this.NavigationService.Navigate(typeof(HomePage));
		});
	}

	/// <summary>
	/// ウィンドウのクローズ要求時に実行されます。
	/// 通常のクローズ要求では破棄をキャンセルしてウィンドウを非表示にし、タスクトレイへ常駐します。
	/// 終了要求済みの場合はキャンセルせず、ウィンドウ位置・サイズの保存を含む通常のクローズ処理に委ねます。
	/// </summary>
	/// <param name="e">クローズイベントの引数。</param>
	/// <returns>完了を表す <see cref="ValueTask"/>。</returns>
	public ValueTask OnClosingAsync(CancelEventArgs e)
	{
		if (this.workerLifetime.IsExitRequested)
			return ValueTask.CompletedTask;

		// 呼び出し元は非同期処理の完了を待たないため、最初に同期的にキャンセルを確定させる
		e.Cancel = true;
		this.serviceProvider.GetRequiredService<MainWindow>().Hide();

		return ValueTask.CompletedTask;
	}

	/// <summary>
	/// 指定された ViewModel 型に対応するインスタンスを DI コンテナから解決します。
	/// </summary>
	/// <param name="viewModelType">解決する ViewModel の型。</param>
	/// <returns>解決した ViewModel のインスタンス。</returns>
	protected override object ResolveViewModel(Type viewModelType)
	{
		return this.serviceProvider.GetRequiredService(viewModelType);
	}
}
