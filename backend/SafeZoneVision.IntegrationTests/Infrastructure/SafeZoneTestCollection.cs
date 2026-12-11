using Xunit;

namespace SafeZoneVision.IntegrationTests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class SafeZoneTestCollection : ICollectionFixture<SafeZoneApiFactory>
{
    public const string Name = "SafeZonePhase2Integration";
}
