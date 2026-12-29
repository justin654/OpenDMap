using OpenDMap.Editing;

namespace OpenDMap.Tests;

public class LayerOrderTests
{
    private const int G = LayerOrder.Ground, L = LayerOrder.Lying, S = LayerOrder.Standing;

    /// <summary>Every row was seen in the game.</summary>
    public static TheoryData<int[], int[]> Seen => new()
    {
        { [0, 1], [0, 1, G, L, S] },
        { [1, 0], [1, G, 0, L, S] },
        { [0, 2], [0, G, 1, L, S] },
        { [1], [G, 0, L, S] },
        { [2], [G, L, 0, S] },
        { [0, 0], [1, 0, G, L, S] },
        { [5, 6], [G, L, S, 0, 1] },
        { [0, 2, 3], [0, G, 1, 2, L, S] },
        { [0, 3], [0, G, L, 1, S] },
        { [2, 0], [1, G, L, 0, S] },
        { [0, 1, 2, 3, 4, 7], [0, 1, 2, 3, 4, G, L, 5, S] },
    };

    [Theory, MemberData(nameof(Seen))]
    public void Layers_lie_where_the_game_puts_them(int[] indexes, int[] order) => Assert.Equal(order, LayerOrder.Of(indexes));

    [Fact]
    public void New_numbers_give_any_order_again()
    {
        var random = new Random(3);
        for (int run = 0; run < 2000; run++)
        {
            int[] order = [.. Enumerable.Range(0, random.Next(9))];
            random.Shuffle(order);
            var wanted = order.ToList();
            int place = 0;
            foreach (int one in (int[])[G, L, S])
                wanted.Insert(place = random.Next(place, wanted.Count + 1), one);
            // the fixed three keep their own order
            if (wanted.IndexOf(G) > wanted.IndexOf(L) || wanted.IndexOf(L) > wanted.IndexOf(S))
                continue;
            var numbers = LayerOrder.Numbers(wanted);
            Assert.Equal(wanted, LayerOrder.Of([.. numbers.Select(n => n.Index)]).Select(i => i < 0 ? i : numbers[i].Layer));
        }
    }

    [Theory, InlineData(new[] { 0, 1, 2 }), InlineData(new[] { 0, 2 }), InlineData(new[] { 1 }), InlineData(new[] { 0, 1, 2, 3, 4, 7 }),
        InlineData(new[] { 0, 1, 2, 3, 5 })]
    public void The_numbers_of_real_maps_stay_as_they_are(int[] indexes) =>
        Assert.Equal(indexes, LayerOrder.Numbers(LayerOrder.Of(indexes)).Select(n => n.Index));
}
