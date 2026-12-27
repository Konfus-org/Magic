using Magic.Gem;
using Xunit;

namespace Magic.Tests.Gem;

/// <summary>
/// The services of a run: what the host adds, and the parts that are made when a part first asks for them.
/// </summary>
public sealed class ServicesTests
{
    [Fact]
    public void GetGivesTheValueThatWasAdded()
    {
        Services services = new();
        Wheel wheel = new();
        services.Add(wheel);

        Wheel found = services.Get<Wheel>();

        Assert.Same(wheel, found);
    }

    [Fact]
    public void APartIsNotMadeUntilItIsAskedFor()
    {
        int made = 0;
        Services services = new();

        services.Add(typeof(Wheel), "Cart", _ => CountWheel(ref made));

        Assert.Equal(0, made);
    }

    [Fact]
    public void APartIsMadeOneTime()
    {
        int made = 0;
        Services services = new();
        services.Add(typeof(Wheel), "Cart", _ => CountWheel(ref made));
        _ = services.Get<Wheel>();

        _ = services.Get<Wheel>();

        Assert.Equal(1, made);
    }

    [Fact]
    public void APartGetsThePartThatItTakes()
    {
        Services services = new();
        services.Add(typeof(Cart), "Cart", parts => new Cart(parts.Get<Wheel>()));
        services.Add(typeof(Wheel), "Cart", _ => new Wheel());

        Cart cart = services.Get<Cart>();

        Assert.Same(services.Get<Wheel>(), cart.Wheel);
    }

    [Fact]
    public void FindGivesNullForATypeThatNothingProvides()
    {
        Services services = new();

        Wheel? found = services.Find<Wheel>();

        Assert.Null(found);
    }

    [Fact]
    public void GetThrowsForATypeThatNothingProvides()
    {
        Services services = new();

        Assert.Throws<InvalidOperationException>(services.Get<Wheel>);
    }

    [Fact]
    public void APartThatNeedsItselfThrows()
    {
        Services services = new();
        services.Add(typeof(Cart), "Cart", parts => new Cart(parts.Get<Axle>().Wheel));
        services.Add(typeof(Axle), "Cart", parts => new Axle(parts.Get<Cart>().Wheel));

        Assert.Throws<InvalidOperationException>(services.Get<Cart>);
    }

    [Fact]
    public void GetThrowsWhatAPartThrowsAsItIsMade()
    {
        Services services = new();
        services.Add(typeof(Wheel), "Cart", _ => throw new FormatException());

        Assert.Throws<FormatException>(services.Get<Wheel>);
    }

    [Fact]
    public void APartThatFailedIsMadeAgainAtTheNextAsk()
    {
        int tries = 0;
        Services services = new();
        Wheel wheel = new();
        services.Add(typeof(Wheel), "Cart", _ => ++tries == 1 ? throw new FormatException() : wheel);
        _ = Record.Exception(services.Get<Wheel>);

        Wheel? found = services.Find<Wheel>();

        Assert.Same(wheel, found);
    }

    [Fact]
    public void FindOwnerGivesTheGemOfAPart()
    {
        Services services = new();
        services.Add(typeof(Wheel), "Cart", _ => new Wheel());

        string? owner = services.FindOwner(typeof(Wheel));

        Assert.Equal("Cart", owner);
    }

    [Fact]
    public void FindOwnerGivesNullForATypeThatNothingProvides()
    {
        Services services = new();

        string? owner = services.FindOwner(typeof(Wheel));

        Assert.Null(owner);
    }

    [Theory]
    [InlineData(typeof(Wheel), "Wheel")]
    [InlineData(typeof(List<Wheel>), "List<Wheel>")]
    [InlineData(typeof(Dictionary<Wheel, List<Cart>>), "Dictionary<Wheel, List<Cart>>")]
    public void FormatNameWritesATypeAsTheCodeDoes(Type type, string expected)
    {
        string name = Services.FormatName(type);

        Assert.Equal(expected, name);
    }

    private static Wheel CountWheel(ref int made)
    {
        made++;

        return new Wheel();
    }

    private sealed class Wheel;

    private sealed class Cart(Wheel wheel)
    {
        public Wheel Wheel => wheel;
    }

    private sealed class Axle(Wheel wheel)
    {
        public Wheel Wheel => wheel;
    }
}
