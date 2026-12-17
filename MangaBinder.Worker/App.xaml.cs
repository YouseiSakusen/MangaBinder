using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ZLogger;
using ZLogger.Providers;

namespace MangaBinder.Jobs;

/// <summary>
/// Worker アプリケーションのエントリーポイントです。
/// .NET 汎用ホスト（Generic Host）で DI を統合し、タスクトレイに常駐します。
/// </summary>
public partial class App
{
	// .NET 汎用ホスト。OnStartup で構築され、アプリケーション終了まで保持されます。
	private IHost? host;

	// 多重起動防止 Mutex。Worker の稼働中は保持し、実際のアプリケーション終了時に解放します。
	private Mutex? instanceMutex;

	// タスクトレイアイコンの親となる不可視ウィンドウ。
	private TrayWindow? trayWindow;

	// 終了要求の管理。通常のウィンドウクローズ（非表示化）と実際の終了を区別するために使用します。
	private readonly WorkerLifetime workerLifetime = new();

	/// <summary>
	/// ZLogger の出力フォーマットを設定します。
	/// <c>yyyy/MM/dd HH:mm:ss.fff [LogLevel] </c> 形式のタイムスタンプをログ行先頭に付与します。
	/// </summary>
	private static void configureZLogger(ZLoggerOptions options) =>
		options.UsePlainTextFormatter(formatter =>
			formatter.SetPrefixFormatter($"{0:yyyy/MM/dd HH:mm:ss.fff} [{1}] ",
				(in MessageTemplate template, in LogInfo info) =>
					template.Format(info.Timestamp.Local, info.LogLevel)));

	/// <summary>
	/// 保持期間を超えた古い Worker ログを削除します。
	/// AppContext.BaseDirectory/logs 配下の worker_yyyyMMdd_sequence.log 形式のファイルのみを対象とします。
	/// </summary>
	/// <param name="retentionDays">ログの保持日数。</param>
	private static void deleteOldLogFiles(int retentionDays)
	{
		var logsPath = Path.Combine(AppContext.BaseDirectory, "logs");
		if (!Directory.Exists(logsPath))
			return;

		var today = DateTime.Now.Date;
		foreach (var filePath in Directory.GetFiles(logsPath, "worker_*.log"))
		{
			// ファイル名の日付部分（yyyyMMdd）を生成日として扱う
			var match = Regex.Match(Path.GetFileName(filePath), @"^worker_(\d{8})_\d+\.log$");
			if (!match.Success)
				continue;

			if (!DateTime.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var logDate))
				continue;

			if ((today - logDate).Days > retentionDays)
				File.Delete(filePath);
		}
	}

	/// <summary>
	/// .NET 汎用ホストを構築して返します。
	/// 設定ファイル（appsettings.json）は、カレントディレクトリではなく実行ファイルのあるディレクトリを基準に読み込みます。
	/// </summary>
	/// <returns>構築済みの <see cref="IHost"/>。</returns>
	private IHost createHost()
	{
		var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
		{
			ContentRootPath = AppContext.BaseDirectory,
		});

		// ログ出力の開始前に、保持期間を超えた古い Worker ログを削除する（起動時に 1 回のみ）
		deleteOldLogFiles(builder.Configuration.GetValue<int>("Logging:RetentionDays", Constants.DefaultLogRetentionDays));

		builder.Logging.ClearProviders();
		builder.Logging.AddZLoggerRollingFile(options =>
		{
			options.FilePathSelector = (timestamp, sequence) =>
				Path.Combine(AppContext.BaseDirectory, "logs", $"worker_{timestamp:yyyyMMdd}_{sequence}.log");
			options.RollingInterval = RollingInterval.Day;
			configureZLogger(options);
		});

		builder.Services.AddSingleton(this.workerLifetime);
		builder.Services.AddSingleton<TrayIconViewModel>();
		builder.Services.AddWorkerServices();
		builder.Services.AddPages();
		builder.Services.AddNavigationWindow<MainWindow, MainWindowViewModel>();

		return builder.Build();
	}

	/// <summary>
	/// アプリケーション起動時に実行されます。
	/// </summary>
	private async void OnStartup(object sender, StartupEventArgs e)
	{
		// 多重起動防止：Generic Host 構築・ログ出力開始より前に判定する
		this.instanceMutex = WorkerStartup.TryAcquireInstance();
		if (this.instanceMutex is null)
		{
			this.Shutdown();
			return;
		}

		var host = this.createHost();
		this.host = host;

		// WorkerContext の生成は同期待機を含むため、UI スレッドの SynchronizationContext によるデッドロックを避けて別スレッドで初期化する
		await Task.Run(async () =>
		{
			using var scope = host.Services.CreateScope();

			var jobQueueService = scope.ServiceProvider.GetRequiredService<JobQueueService>();
			await jobQueueService.InitializeAsync();
		});

		await host.StartAsync();

		// タスクトレイアイコンは、MainWindow の表示・非表示にかかわらず常に登録する
		this.trayWindow = new TrayWindow
		{
			DataContext = this.host.Services.GetRequiredService<TrayIconViewModel>(),
		};
		this.MainWindow = this.trayWindow;
		this.trayWindow.Show();

		// NotifyIcon は描画時に登録されるため、描画の完了を待ってから登録状態を確認する
		await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
		if (!this.trayWindow.TrayNotifyIcon.IsRegistered)
			throw new InvalidOperationException("タスクトレイアイコンの登録に失敗しました。");

		// 非表示起動の場合は MainWindow を生成せず、タスクトレイからの表示要求まで遅延する
		if (!WorkerStartup.IsHiddenStart(e.Args))
			this.host.Services.GetRequiredService<MainWindow>().Show();
	}

	/// <summary>
	/// Windows のシャットダウン・ログオフ時に実行されます。
	/// ウィンドウの非表示化ではなく、実際の終了として扱わせます。
	/// </summary>
	private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
	{
		this.workerLifetime.MarkExitRequested();
	}

	/// <summary>
	/// アプリケーション終了時に実行されます。
	/// 非同期のまま処理を返すとプロセスが先に終了するため、同期的に完了を待機します。
	/// </summary>
	private void OnExit(object sender, ExitEventArgs e)
	{
		this.releaseResources();
	}

	/// <summary>
	/// タスクトレイアイコン・Generic Host（ログ出力を含む）・Mutex を解放します。重複して呼び出しても安全です。
	/// </summary>
	private void releaseResources()
	{
		try
		{
			this.trayWindow?.TrayNotifyIcon.Dispose();
			this.trayWindow = null;

			if (this.host is not null)
			{
				var currentHost = this.host;
				this.host = null;

				// UI スレッドの SynchronizationContext によるデッドロックを避けるため、別スレッドで停止を待機する
				Task.Run(() => currentHost.StopAsync()).GetAwaiter().GetResult();
				currentHost.Dispose();
			}
		}
		finally
		{
			this.instanceMutex?.Dispose();
			this.instanceMutex = null;
		}
	}

	/// <summary>
	/// 未処理例外が発生した際に実行されます。
	/// </summary>
	private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
	{
		if (this.host is null)
		{
			// Generic Host 生成前は Logger が使用できないため、ユーザーへ通知してアプリを終了する
			e.Handled = true;
			this.workerLifetime.MarkExitRequested();
			System.Windows.MessageBox.Show(
				$"起動処理中にエラーが発生しました。\n\n{e.Exception}",
				"MangaBinder.Workerを起動できません",
				MessageBoxButton.OK,
				MessageBoxImage.Error);
			this.Shutdown();
			return;
		}

		this.host.Services.GetRequiredService<ILogger<App>>().ZLogError(e.Exception, $"未処理例外が発生しました");

		// 例外は握り潰さずプロセスを終了させる。ZLogger は非同期で出力するため、終了前にホストを破棄してログを確実に書き出す
		e.Handled = false;
		this.releaseResources();
	}
}
