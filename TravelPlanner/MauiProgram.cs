using Microsoft.Extensions.Logging;
using Syncfusion.Maui.Core.Hosting;
using Syncfusion.Maui.Toolkit.Hosting;
using TravelPlanner.Services;
using TravelPlanner.ViewModels;
using Syncfusion.Licensing;

namespace TravelPlanner;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		// Register Syncfusion license as early as possible to avoid PlatformNotSupportedException on iOS
		// var syncfusionKey = Environment.GetEnvironmentVariable("SYNCFUSION_LICENSE_KEY");
		// if (!string.IsNullOrWhiteSpace(syncfusionKey))
		// {
		// 	SyncfusionLicenseProvider.RegisterLicense(syncfusionKey);
		// }

		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseMauiMaps()
			.ConfigureSyncfusionToolkit()
			.ConfigureSyncfusionCore()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

			builder.Services.AddSingleton<OpenAIServices>(); 
			builder.Services.AddTransient<TravelPlannerViewModel>(); 
			builder.Services.AddTransient<MainPage>();

#if DEBUG
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
