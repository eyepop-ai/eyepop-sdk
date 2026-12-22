using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EyePop.Tests;

public class AddEyePopTests
{
    [Fact]
    public void AddEyePop_registers_the_Config_it_is_given()
    {
        var config = new Config(ApiKey: "k");

        var registered = Assert.Single(new ServiceCollection().AddEyePop(config));

        Assert.Equal((typeof(Config), ServiceLifetime.Singleton), (registered.ServiceType, registered.Lifetime));
        Assert.Same(config, registered.ImplementationInstance);
    }

    [Fact]
    public void AddEyePop_without_a_Config_registers_one_that_leaves_every_value_to_the_environment() =>
        Assert.Equal(new Config(), Assert.Single(new ServiceCollection().AddEyePop()).ImplementationInstance);
}
