using Microsoft.Extensions.DependencyInjection;
using Odyssey.Core.Recipes.Import;

namespace Odyssey.Core.Recipes;

public static class RecipesServiceCollectionExtensions
{
    /// <summary>
    /// Recipes (issue #525), gated by the <c>recipes.*</c> claims only, and the API's half of the AI import (issue
    /// #602): it enqueues, reads and accepts; the worker sends. The caller must also call <c>AddFileAnalysis</c>,
    /// which supplies the shared processor settings and transport timeout the import graph reads.
    /// </summary>
    public static IServiceCollection AddRecipes(this IServiceCollection services)
    {
        services.AddScoped<RecipeService>();
        services.AddScoped<RecipeTagService>();
        services.AddRecipeImport();
        services.AddScoped<RecipeImportService>();
        return services;
    }
}
