using Microsoft.Extensions.DependencyInjection;
using Odyssey.Core.Journal;

namespace Odyssey.Core.Books;

public static class BooksServiceCollectionExtensions
{
    /// <summary>
    /// Books (issue #527), gated by the <c>books.*</c> claims only. <see cref="IContactBookCredits"/> lets the
    /// Journal-side contact delete ask about book credits without referencing this namespace.
    /// </summary>
    public static IServiceCollection AddBooks(this IServiceCollection services)
    {
        services.AddScoped<BookService>();
        services.AddScoped<BookTagService>();
        services.AddScoped<IContactBookCredits, ContactBookCredits>();
        return services;
    }
}
