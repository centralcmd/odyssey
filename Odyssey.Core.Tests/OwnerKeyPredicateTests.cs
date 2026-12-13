using System.Linq.Expressions;
using Odyssey.Core.Finance;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// <see cref="OwnerKeyPredicate"/> on its own: equality and inequality on the selected key, and the value read from a
/// closure, so EF parameterises it rather than inlining a constant.
/// </summary>
public class OwnerKeyPredicateTests
{
    private sealed record Row(Guid OwnerId, string Name);

    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-0000000000bb");

    private static readonly Row[] Rows = [new(A, "a1"), new(B, "b1"), new(A, "a2")];

    [Fact]
    public void Is_keeps_only_the_rows_whose_key_equals_the_value()
    {
        var predicate = OwnerKeyPredicate.Is<Row>(r => r.OwnerId, A).Compile();

        Assert.Equal(["a1", "a2"], Rows.Where(predicate).Select(r => r.Name));
    }

    [Fact]
    public void IsNot_keeps_only_the_rows_whose_key_differs_from_the_value()
    {
        var predicate = OwnerKeyPredicate.IsNot<Row>(r => r.OwnerId, A).Compile();

        Assert.Equal(["b1"], Rows.Where(predicate).Select(r => r.Name));
    }

    [Fact]
    public void The_predicate_reuses_the_key_selectors_parameter()
    {
        Expression<Func<Row, Guid>> key = r => r.OwnerId;

        var predicate = OwnerKeyPredicate.Is(key, A);

        Assert.Same(key.Parameters[0], Assert.Single(predicate.Parameters));
        Assert.Equal(ExpressionType.Equal, predicate.Body.NodeType);
    }

    [Fact]
    public void The_value_is_read_from_a_closure_not_inlined_as_a_constant()
    {
        var predicate = OwnerKeyPredicate.Is<Row>(r => r.OwnerId, B);

        var right = Assert.IsAssignableFrom<MemberExpression>(((BinaryExpression)predicate.Body).Right);
        Assert.IsAssignableFrom<ConstantExpression>(right.Expression);
        Assert.Equal(B, Expression.Lambda<Func<Guid>>(right).Compile()());
    }
}
