using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OnboardingDemo.Application.Data;

// Used only by `dotnet ef` at design time so migrations can be scaffolded
// without booting the full Aspire-wired Program.cs.
public class OnboardingDbContextFactory : IDesignTimeDbContextFactory<OnboardingDbContext>
{
    public OnboardingDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<OnboardingDbContext>()
            .UseNpgsql("Host=localhost;Database=onboarding;Username=postgres;Password=postgres")
            .Options;
        return new OnboardingDbContext(options);
    }
}
