using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ACI.WebApi.Tests;

/// <summary>
/// Custom WebApplicationFactory for integration testing.
/// Uses in-memory database for isolated test runs.
/// </summary>
public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    /// <summary>
    /// Whether the outbox's background dispatcher runs. Off by default: a test sends what
    /// is queued when it chooses (DispatchOutboxAsync), so what it sees does not depend on
    /// when a background loop happened to wake.
    /// </summary>
    protected virtual bool RunsOutboxInBackground => false;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        // No mail, ever. The Testing environment loads appsettings.json, where
        // Email:SmtpHost is smtp.sendgrid.net — so anything that sends (invitations,
        // a contract going out for signature) opened a real SMTP connection and hung
        // until the HttpClient's 100-second timeout. An empty host is the sender's
        // documented "log it instead of sending it" path, which is what a test host
        // wants: the code under test still runs, and emailSent comes back false,
        // which is a state the product is careful to report honestly.
        builder.ConfigureAppConfiguration(config =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:SmtpHost"] = "",
                ["Email:LogResetLinksWhenSmtpNotConfigured"] = "true",
            });
        });

        builder.ConfigureServices(services =>
        {
            // None of the app's own background jobs runs in a test host unless the test asks
            // (RunsOutboxInBackground): a test runs the job it needs when it chooses (the outbox,
            // reminders, sequences and campaigns each have a way), so what it sees does not depend
            // on when a loop woke. Fifteen loops started with every one of ~1,600 hosts also kept
            // the test machine busy for nothing, and slowed the tests that time out under load.
            TestHosts.RemoveBackgroundJobs(services, RunsOutboxInBackground ? [typeof(ACI.WebApi.Services.OutboxDispatcherBackgroundService)] : []);

            // Remove existing DbContext registration
            var descriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
            
            if (descriptor != null)
            {
                services.Remove(descriptor);
            }
            
            // Remove the existing AppDbContext registration
            services.RemoveAll(typeof(AppDbContext));

            // Add in-memory database for testing with a unique name per factory instance
            var dbName = $"TestDb_{Guid.NewGuid()}";
            services.AddDbContext<AppDbContext>((provider, options) =>
            {
                options.UseInMemoryDatabase(dbName).AddInterceptors(provider.GetRequiredService<ACI.Infrastructure.Services.Assistant.SearchFreshness>());
            });

            // Build service provider
            var sp = services.BuildServiceProvider();

            // Create database and seed data
            using var scope = sp.CreateScope();
            var scopedServices = scope.ServiceProvider;
            var db = scopedServices.GetRequiredService<AppDbContext>();
            
            // Ensure database is created
            db.Database.EnsureCreated();
        });
    }
    
    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Set test environment variables before host creation
        Environment.SetEnvironmentVariable("JWT__Secret", "TestSecretKeyForIntegrationTestsThatIsLongEnoughToBeValid12345");
        Environment.SetEnvironmentVariable("JWT__Issuer", "TestIssuer");
        Environment.SetEnvironmentVariable("JWT__Audience", "TestAudience");
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", "Data Source=:memory:");
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
        Environment.SetEnvironmentVariable("OpenAI__ApiKey", "test-api-key");
        
        return base.CreateHost(builder);
    }
}
