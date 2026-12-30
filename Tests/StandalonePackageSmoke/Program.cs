using Ekom.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using System.Reflection;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using IOrderPayments = Ekom.Services.IOrderPayments;

var scenario = args.Single();
var assemblies = Directory.GetFiles(AppContext.BaseDirectory, "Ekom.Payments.*.dll")
    .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)))
    .ToArray();
foreach (var assembly in assemblies.Append(typeof(IPaymentProvider).Assembly).Append(typeof(IUmbracoBuilder).Assembly))
{
    var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    Console.WriteLine($"{assembly.GetName().Name} {version}: {assembly.Location}");
}

if (scenario == "Baseline")
{
    var oldAdapter = assemblies.Single(x => x.GetName().Name == "Ekom.Payments.U19");
    try
    {
        oldAdapter.GetTypes();
    }
    catch (ReflectionTypeLoadException ex)
    {
        var errors = string.Join(Environment.NewLine, ex.LoaderExceptions.Select(x => x?.Message));
        Require(errors.Contains(nameof(IPaymentExecutionContext), StringComparison.Ordinal)
            && errors.Contains(nameof(IUmbracoService), StringComparison.Ordinal), errors);
        Console.WriteLine(errors);
        return;
    }
    throw new InvalidOperationException("The 1.0.0 package did not reproduce the expected loader errors.");
}

var types = assemblies.SelectMany(assembly => assembly.GetTypes()).ToArray();
Require(assemblies.Single(x => x.GetName().Name == "Ekom.Payments.Core").GetName().Version == new Version(1, 1, 9, 0),
    "The smoke test did not resolve Ekom.Payments.Core 1.1.9.");
var providers = types.Where(type => !type.IsAbstract && typeof(IPaymentProvider).IsAssignableFrom(type)).ToArray();
var expected = scenario == "Current"
    ? new[] { "borgun", "teyaConsumerloans", "teyaHostedCheckout" }
    : ["borgun", "teyaConsumerloans"];
Require(providers.Length == expected.Length, $"Unexpected provider types: {string.Join(", ", providers.Select(x => x.FullName))}");
foreach (var alias in expected)
{
    Require(EkomPayments.PaymentProviderNames.Contains(alias, StringComparer.OrdinalIgnoreCase), $"Provider not discovered: {alias}");
}

var builder = DispatchProxy.Create<IUmbracoBuilder, TestUmbracoBuilder>();
builder.Services.AddLogging();
builder.Services.AddSingleton<IConfiguration>(builder.Config);
builder.Services.AddSingleton<IWebHostEnvironment>(new TestWebHostEnvironment());
builder.Services.AddSingleton<IHostApplicationLifetime>(new TestApplicationLifetime());

var composer = (IComposer)Activator.CreateInstance(types.Single(x => x.FullName == "Ekom.Payments.Umb.EkomPaymentsComposer"))!;
composer.Compose(builder);
var umbracoService = builder.Services.Single(x => x.ServiceType == typeof(IUmbracoService)).ImplementationType;
var executionContext = builder.Services.Single(x => x.ServiceType == typeof(IPaymentExecutionContext)).ImplementationType;
Require(umbracoService?.Assembly.GetName().Name == "Ekom.Payments.U19", "Missing Umbraco settings reader");
Require(executionContext?.Assembly.GetName().Name == "Ekom.Payments.U19", "Missing Umbraco execution context");
Require(builder.Services.Any(x => x.ServiceType == typeof(EkomPayments)), "Missing payment provider registry");

// The real Umbraco environment provides the context factory. A proxy lets DI construct
// the payment worker, and throws if anything actually tries to open a CMS context.
builder.Services.AddSingleton(DispatchProxy.Create<Umbraco.Cms.Core.Web.IUmbracoContextFactory, UnusedContextFactory>());
builder.Services.AddSingleton(DispatchProxy.Create<IUmbracoService, UnusedContextFactory>());
using var services = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
Require(services.GetRequiredService<IOrderPayments>().GetType().Assembly.GetName().Name == "Ekom.Payments.AspNetCore",
    "Missing standalone payment persistence");
Require(services.GetServices<IHostedService>().Any(x => x.GetType().Name == "TeyaConsumerloansHostedService"),
    "The Consumer Loans polling worker was not registered");
Require(services.GetServices<IStartupFilter>().Any(x => x.GetType().Name == "StandalonePaymentsStartupFilter"),
    "The standalone payment storage initializer was not registered");
services.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext();
var registry = services.GetRequiredService<EkomPayments>();
foreach (var alias in expected)
{
    Require(providers.Contains(registry.GetPaymentProvider(alias).GetType()), $"Provider could not be activated: {alias}");
}
Console.WriteLine($"Enumerated {types.Length} payment plugin types and verified standalone registration for {scenario}.");

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

class TestUmbracoBuilder : DispatchProxy
{
    private readonly IServiceCollection _services = new ServiceCollection();
    private readonly IConfiguration _config = new ConfigurationBuilder().Build();

    protected override object Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        "get_Services" => _services,
        "get_Config" => _config,
        _ => throw new NotSupportedException(targetMethod?.Name),
    };
}

class UnusedContextFactory : DispatchProxy
{
    protected override object Invoke(MethodInfo? targetMethod, object?[]? args) =>
        throw new InvalidOperationException("The smoke test must not open an Umbraco context.");
}

sealed class TestWebHostEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = typeof(TestWebHostEnvironment).Assembly.GetName().Name!;
    public string EnvironmentName { get; set; } = Environments.Production;
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public string WebRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}

sealed class TestApplicationLifetime : IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;
    public CancellationToken ApplicationStopping => CancellationToken.None;
    public CancellationToken ApplicationStopped => CancellationToken.None;
    public void StopApplication() => throw new NotSupportedException();
}
