using Microsoft.Extensions.DependencyInjection;
using MangaBinder.Jobs.Settings;
using Wpf.Ui;

namespace MangaBinder.Jobs;

/// <summary>
/// <see cref="IServiceCollection"/> の拡張メソッドを提供します。
/// </summary>
public static class ServiceCollectionExtensions
{
	/// <summary>
	/// ページ（View）と、ナビゲーションに必要なサービスを DI コンテナに登録します。
	/// </summary>
	/// <param name="services">DI サービスコレクション。</param>
	/// <returns>メソッドチェーン用に <paramref name="services"/> を返します。</returns>
	public static IServiceCollection AddPages(this IServiceCollection services)
	{
		services.AddNavigationPage<HomePage, HomePageViewModel>(ServiceLifetime.Singleton);
		services.AddNavigationPage<SettingsPage, SettingsPageViewModel>(ServiceLifetime.Singleton);
		services.AddSingleton<ISnackbarService, SnackbarService>();
		services.AddSingleton<IContentDialogService, ContentDialogService>();

		return services;
	}
}
