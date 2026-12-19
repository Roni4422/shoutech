using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using ShouTech.App.Services;
using ShouTech.App.Views;
using ShouTech.Application.Services;
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

public sealed class AppHostDiRegistrationTests
{
    [Fact]
    public void DesktopComposition_RegistersExpectedLifetimes()
    {
        var services = new ServiceCollection();
        AppHost.ConfigureDesktopServices(services);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(ILogServ) &&
            descriptor.Lifetime == ServiceLifetime.Singleton);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IAuthSvc) &&
            descriptor.Lifetime == ServiceLifetime.Singleton);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(JournalRepository) &&
            descriptor.Lifetime == ServiceLifetime.Scoped);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(JournalService) &&
            descriptor.Lifetime == ServiceLifetime.Scoped);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(CompanyDbCtx) &&
            descriptor.Lifetime == ServiceLifetime.Scoped);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(MWin) &&
            descriptor.Lifetime == ServiceLifetime.Transient);

        Assert.Equal(
            2,
            services.Where(descriptor =>
                descriptor.ServiceType == typeof(CshWin) &&
                descriptor.Lifetime == ServiceLifetime.Transient).Count());
    }
}
