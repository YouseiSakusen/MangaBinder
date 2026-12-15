using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using R3;

namespace MangaBinder.Jobs;

/// <summary>
/// タスクトレイアイコンの ViewModel です。
/// コンテキストメニューおよび左ダブルクリックの操作を Command として公開します。
/// </summary>
public sealed class TrayIconViewModel : IDisposable
{
	/// <summary>DI コンテナのサービスプロバイダー。MainWindow の遅延解決に使用します。</summary>
	private readonly IServiceProvider serviceProvider;

	/// <summary>アプリケーションの終了要求を管理するオブジェクト。</summary>
	private readonly WorkerLifetime workerLifetime;

	/// <summary>Command 等の購読解除用。</summary>
	private DisposableBag disposableBag;

	/// <summary>
	/// MainWindow を表示・復元する Command です。
	/// コンテキストメニューの「MangaBinder.Workerを開く」と左ダブルクリックで共用します。
	/// </summary>
	public ReactiveCommand<Unit> ShowMainWindowCommand { get; }

	/// <summary>
	/// Worker 自体を終了する Command です。
	/// </summary>
	public ReactiveCommand<Unit> ExitCommand { get; }

	/// <summary>
	/// <see cref="TrayIconViewModel"/> の新しいインスタンスを初期化します。
	/// </summary>
	/// <param name="serviceProvider">DI コンテナのサービスプロバイダー。</param>
	/// <param name="workerLifetime">アプリケーションの終了要求を管理するオブジェクト。</param>
	public TrayIconViewModel(IServiceProvider serviceProvider, WorkerLifetime workerLifetime)
	{
		this.serviceProvider = serviceProvider;
		this.workerLifetime = workerLifetime;

		this.ShowMainWindowCommand = new ReactiveCommand<Unit>()
			.AddTo(ref this.disposableBag);
		this.ShowMainWindowCommand.Subscribe(_ => this.showMainWindow());

		this.ExitCommand = new ReactiveCommand<Unit>()
			.AddTo(ref this.disposableBag);
		this.ExitCommand.Subscribe(_ => this.workerLifetime.RequestExit());
	}

	/// <summary>
	/// 既存の MainWindow を表示してアクティブにします。
	/// 最小化されている場合は復元し、最大化状態などの既存のウィンドウ状態は維持します。
	/// 表示のたびに Page へ遷移することはなく、常に最前面表示にもしません。
	/// </summary>
	private void showMainWindow()
	{
		var mainWindow = this.serviceProvider.GetRequiredService<MainWindow>();

		if (!mainWindow.IsVisible)
			mainWindow.Show();

		if (mainWindow.WindowState == WindowState.Minimized)
			SystemCommands.RestoreWindow(mainWindow);

		mainWindow.Activate();
	}

	/// <inheritdoc/>
	public void Dispose()
	{
		this.disposableBag.Dispose();
	}
}
