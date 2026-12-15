using System.Windows;

namespace MangaBinder.Jobs;

/// <summary>
/// Worker アプリケーションの終了要求を管理します。
/// 通常のウィンドウクローズ要求（非表示化）と、実際のアプリケーション終了を区別するために使用します。
/// </summary>
public sealed class WorkerLifetime
{
	/// <summary>
	/// アプリケーションの終了が要求済みかどうかを取得します。
	/// </summary>
	public bool IsExitRequested { get; private set; }

	/// <summary>
	/// アプリケーションの終了が要求済みであることを記録します。
	/// Windows のシャットダウン・ログオフ等、WPF が自動的に終了処理を開始する場合に使用します。
	/// </summary>
	public void MarkExitRequested()
	{
		this.IsExitRequested = true;
	}

	/// <summary>
	/// Worker 自体を終了します。
	/// </summary>
	public void RequestExit()
	{
		this.MarkExitRequested();
		Application.Current.Shutdown();
	}
}
