using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MangaBinder.Jobs;

/// <summary>
/// Worker アプリケーションのエントリーポイントです。
/// .NET 汎用ホスト（Generic Host）で DI を統合します。
/// </summary>
public partial class App
{
	// .NET 汎用ホスト。OnStartup で構築され、アプリケーション終了まで保持されます。
	private IHost? host;

	/// <summary>
	/// .NET 汎用ホストを構築して返します。
	/// </summary>
	/// <returns>構築済みの <see cref="IHost"/>。</returns>
	private IHost createHost()
	{
		return Host
			.CreateDefaultBuilder()
			.ConfigureServices((context, services) =>
			{
				services.AddPages();
				services.AddNavigationWindow<MainWindow, MainWindowViewModel>();
			})
			.Build();
	}

	/// <summary>
	/// アプリケーション起動時に実行されます。
	/// </summary>
	private async void OnStartup(object sender, StartupEventArgs e)
	{
		this.host = this.createHost();
		await this.host.StartAsync();

		var mainWindow = this.host.Services.GetRequiredService<MainWindow>();
		this.MainWindow = mainWindow;
		mainWindow.Show();
	}

	/// <summary>
	/// アプリケーション終了時に実行されます。
	/// </summary>
	private async void OnExit(object sender, ExitEventArgs e)
	{
		if (this.host is null)
			return;

		await this.host.StopAsync();
		this.host.Dispose();
	}
}
