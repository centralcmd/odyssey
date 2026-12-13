using System.Linq.Expressions;

namespace Odyssey.Core.Finance;

/// <summary>
/// Builds <c>row =&gt; key(row) == value</c> from a key selector, for the owner-generic services
/// (issue #718 DU-3) whose subclasses name their keys as expressions. The value is read from a closure,
/// so EF sends it as a parameter exactly as an inline lambda over a captured local does.
/// </summary>
internal static class OwnerKeyPredicate
{
    public static Expression<Func<T, bool>> Is<T>(Expression<Func<T, Guid>> key, Guid value) =>
        Build(key, value, Expression.Equal);

    public static Expression<Func<T, bool>> IsNot<T>(Expression<Func<T, Guid>> key, Guid value) =>
        Build(key, value, Expression.NotEqual);

    private static Expression<Func<T, bool>> Build<T>(
        Expression<Func<T, Guid>> key, Guid value, Func<Expression, Expression, BinaryExpression> compare)
    {
        Expression<Func<Guid>> captured = () => value;
        return Expression.Lambda<Func<T, bool>>(compare(key.Body, captured.Body), key.Parameters);
    }
}
