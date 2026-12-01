using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Store.Service.EntityService;
using Store.Service.ProviderService;

namespace Store.Service;

public static class Configuration
{
    public static IServiceCollection ConfigurationStoreService(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<KavenegarOptions>(configuration.GetSection(KavenegarOptions.SectionName));
        services.Configure<MellatPaymentOptions>(configuration.GetSection(MellatPaymentOptions.SectionName));
        services.Configure<TorobPayOptions>(configuration.GetSection(TorobPayOptions.SectionName));
        services.AddMemoryCache();
        services.AddHttpClient<KavenegarSmsService>(client =>
            client.BaseAddress = new Uri("https://api.kavenegar.com/"));
        services.AddHttpClient<MellatPaymentService>(client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<TorobPayService>((provider, client) =>
        {
            var settings = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TorobPayOptions>>().Value;
            client.BaseAddress = new Uri(settings.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddScoped<CategoryService>();
        services.AddScoped<ProductService>();
        services.AddScoped<AttributeService>();
        services.AddScoped<FileService>();
        services.AddScoped<AccountService>();
        services.AddScoped<SellerService>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<LocationService>();
        return services;
    }
}
