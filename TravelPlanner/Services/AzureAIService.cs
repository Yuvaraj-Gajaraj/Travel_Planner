using System.Threading;
using System.Threading.Tasks;
using TravelPlanner.Models;

namespace TravelPlanner.Services
{
    /// <summary>
    /// Backward-compatible wrapper that forwards to OpenAIServices.
    /// </summary>
    public class AzureAIService
    {
        private readonly OpenAIServices _inner = new();

        public Task<TripRecommendation> GetTripRecommendationsAsync(TripInput input, CancellationToken ct = default)
            => _inner.GetTripRecommendationsAsync(input, ct);
    }
}
