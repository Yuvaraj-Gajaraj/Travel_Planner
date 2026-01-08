using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using TravelPlanner.Models;
using TravelPlanner.Services;
using Syncfusion.Maui.AIAssistView;

namespace TravelPlanner.ViewModels;

public class TravelPlannerViewModel : INotifyPropertyChanged
{
    private readonly OpenAIServices _aiService;
    private AssistItem? _interestsPromptItem;

    // Remove the latest matching user request item to avoid clutter during multi-select flows
    void RemoveLatestUserRequest(string text)
    {
        for (int i = AssistItems.Count - 1; i >= 0; i--)
        {
            if (AssistItems[i] is AssistItem ai && ai.IsRequested && string.Equals(ai.Text?.Trim(), text?.Trim(), StringComparison.Ordinal))
            {
                AssistItems.RemoveAt(i);
                break;
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnPropertyChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    // Conversation
    public ObservableCollection<IAssistItem> AssistItems { get; } = new();
    public ConversationStep Step { get => _step; set { _step = value; OnPropertyChanged(); } }
    private ConversationStep _step = ConversationStep.None;

    // Inputs
    public string Destination { get => _destination; set { _destination = value; OnPropertyChanged(); } }
    private string _destination = string.Empty;

    public DateTime? StartDate { get => _startDate; set { _startDate = value; OnPropertyChanged(); } }
    private DateTime? _startDate;

    public DateTime? EndDate { get => _endDate; set { _endDate = value; OnPropertyChanged(); } }
    private DateTime? _endDate;

    public string TripType { get => _tripType; set { _tripType = value; OnPropertyChanged(); } }
    private string _tripType = string.Empty;

    public ObservableCollection<string> Interests { get; } = new();
    // Suggestions shown in SfAIAssistView
    public ObservableCollection<ISuggestion> Suggestions { get; } = new();

    // Outputs
    public ObservableCollection<PlaceCard> TopPlaces { get; } = new();
    public ObservableCollection<PlaceCard> Hotels { get; } = new();
    public ObservableCollection<PlaceCard> FoodSpots { get; } = new();
    public string DestinationSummary { get => _destinationSummary; set { _destinationSummary = value; OnPropertyChanged(); } }
    private string _destinationSummary = string.Empty;

    public string ConsolidatedDetails { get => _consolidatedDetails; set { _consolidatedDetails = value; OnPropertyChanged(); } }
    private string _consolidatedDetails = string.Empty;

    public string ValidationMessage { get => _validationMessage; set { _validationMessage = value; OnPropertyChanged(); } }
    private string _validationMessage = string.Empty;

    public bool IsBusy { get => _isBusy; set { _isBusy = value; OnPropertyChanged(); } }
    private bool _isBusy;

    public ICommand StartConversationCommand { get; }
    public ICommand HandleUserInputCommand { get; }

    public TravelPlannerViewModel(OpenAIServices aiService)
    {
        _aiService = aiService;

        StartConversationCommand = new Command(() =>
        {
            AssistItems.Clear();
            Step = ConversationStep.Destination;
            AddBotText("Which place do you want to plan a trip to?");
        });

        HandleUserInputCommand = new Command<string>(async text => await HandleUserInputAsync(text));
    }

    public async Task HandleUserInputAsync(string? userText)
    {
        if (string.IsNullOrWhiteSpace(userText)) return;
        // NOTE: The AIAssistView already renders the user's message in AssistItems.
        // Avoid adding a duplicate user entry here.

        switch (Step)
        {
            case ConversationStep.Destination:
                Destination = userText.Trim();
                Step = ConversationStep.Dates;
                Suggestions.Clear();
                AddBotText("Please pick your dates using the calendar popup. Start date must be after today.");
                break;
            case ConversationStep.Dates:
                if (!StartDate.HasValue)
                {
                    if (TryParseFutureDate(userText, out var s)) { StartDate = s; }
                }
                else if (!EndDate.HasValue)
                {
                    if (TryParseFutureDate(userText, out var e) && e > StartDate)
                    {
                        EndDate = e;
                        Step = ConversationStep.TripType;

                        // Show trip-type choices as suggestions attached to this bot response
                        AddBotTextWithSuggestions(
                            "What kind of trip is this? Pick a suggestion below.",
                            new[] { "Couple", "Solo", "Friends", "Family" }
                        );
                    }
                    else { AddBotText("Invalid end date. It must be after the start date."); }
                }
                break;
            case ConversationStep.TripType:
                TripType = userText.Trim();
                Step = ConversationStep.Interests;
                Suggestions.Clear();
                _interestsPromptItem = AddBotTextWithSuggestions(
                    "Select your interests using the suggestions below (you can pick multiple) and tap Done.",
                    new[] { "Food", "Hidden Places", "Adventure", "Shopping", "Culture", "Beaches", "Mountains", "Nightlife", "History", "Relaxation", "Art", "Nature", "Photography", "Done" }
                );
                break;
            case ConversationStep.Interests:
                {
                    var text = userText.Trim();

                    // Remove the just-added user request bubble for interim selections
                    if (!string.Equals(text, "Done", StringComparison.OrdinalIgnoreCase))
                        RemoveLatestUserRequest(text);

                    // If user taps Done and at least one interest selected, proceed to build
                    if (string.Equals(text, "Done", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Interests.Count == 0)
                        {
                            if (_interestsPromptItem != null)
                                _interestsPromptItem.Text = "Please select at least one interest, then tap Done.";
                            break;
                        }

                        Step = ConversationStep.Building;
                        await BuildTripAsync();
                        Step = ConversationStep.Done;
                        Suggestions.Clear();
                        _interestsPromptItem = null;
                        AddBotText("Trip plan generated. Open the drawer to view consolidated details.");
                        break;
                    }

                    // Otherwise, accumulate selected interests (support comma-separated input too)
                    foreach (var i in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!string.IsNullOrWhiteSpace(i) && !Interests.Contains(i))
                            Interests.Add(i);
                    }

                    if (_interestsPromptItem != null)
                    {
                        var sel = Interests.Count > 0 ? string.Join(", ", Interests) : "none";
                        _interestsPromptItem.Text = $"Selected: {sel}. Select more or tap Done.";
                        if (_interestsPromptItem.Suggestion is AssistItemSuggestion ais)
                        {
                            var options = new[] { "Food", "Hidden Places", "Adventure", "Shopping", "Culture", "Beaches", "Mountains", "Nightlife", "History", "Relaxation", "Art", "Nature", "Photography", "Done" };
                            ais.Items = new List<ISuggestion>(options.Select(s => (ISuggestion)new AssistSuggestion { Text = s }));
                        }
                    }
                }
                break;
        }
    }

    static bool TryParseFutureDate(string text, out DateTime? date)
    {
        if (DateTime.TryParse(text, out var d) && d > DateTime.Today) { date = d; return true; }
        date = null; return false;
    }

    void AddBotText(string text) => AssistItems.Add(new AssistItem { Text = text, IsRequested = false });
    void AddUserText(string text) => AssistItems.Add(new AssistItem { Text = text, IsRequested = true });

    // Adds a bot message with in-item suggestions and returns the created item so callers can update it later
    AssistItem AddBotTextWithSuggestions(string text, IEnumerable<string> suggestions)
    {
        var item = new AssistItem
        {
            Text = text,
            IsRequested = false,
            Suggestion = new AssistItemSuggestion
            {
                Items = new List<ISuggestion>(
                    suggestions.Select(s => (ISuggestion)new AssistSuggestion { Text = s })
                )
            }
        };
        AssistItems.Add(item);
        return item;
    }

    async Task BuildTripAsync()
    {
        IsBusy = true;
        try
        {
            var input = new TripInput
            {
                Destination = Destination,
                StartDate = StartDate,
                EndDate = EndDate,
                TripType = TripType,
                Interests = Interests.ToList()
            };

            var rec = await _aiService.GetTripRecommendationsAsync(input);

            // Defensive normalization to guarantee UI text presence
            async Task NormalizeList(List<PlaceCard>? list, string fallback)
            {
                if (list == null) return;
                foreach (var it in list)
                {
                    if (it == null) continue;
                    if (string.IsNullOrWhiteSpace(it.Name)) it.Name = fallback;
                    if (string.IsNullOrWhiteSpace(it.Address)) it.Address = "Address not available";
                    if (await IsValidLink(it.ImageUrl)) it.ImageUrl = "https://placehold.co/600x400?text=Image%0AComing%20Soon";
                    if (it.Rating <= 0) it.Rating = 4.2;
                }
            }

            _ = NormalizeList(rec.TopPlaces, "Attraction");
            _ = NormalizeList(rec.Hotels, "Hotel");
            _ = NormalizeList(rec.FoodSpots, "Food Spot");

            DestinationSummary = string.IsNullOrWhiteSpace(rec.DestinationSummary)
                ? $"Trip to {Destination}"
                : rec.DestinationSummary;

            ReplaceItems(TopPlaces, rec.TopPlaces ?? new());
            ReplaceItems(Hotels, rec.Hotels ?? new());
            ReplaceItems(FoodSpots, rec.FoodSpots ?? new());

            ConsolidatedDetails = $"Destination: {Destination}\nDates: {StartDate:yyyy-MM-dd} - {EndDate:yyyy-MM-dd}\nTrip Type: {TripType}\nInterests: {string.Join(", ", Interests)}\n\nTop Places: {string.Join(", ", TopPlaces.Select(p => p.Name))}\nHotels: {string.Join(", ", Hotels.Select(h => h.Name))}\nFood: {string.Join(", ", FoodSpots.Select(f => f.Name))}";

            // AddBotText(DestinationSummary);
            // foreach (var p in TopPlaces) AddBotText($"Place: {p.Name} — {p.Address} (⭐ {p.Rating:F1})");
            // foreach (var h in Hotels) AddBotText($"Hotel: {h.Name} — {h.Address} (⭐ {h.Rating:F1})");
            // foreach (var f in FoodSpots) AddBotText($"Food: {f.Name} — {f.Address} (⭐ {f.Rating:F1})");
        }
        catch (Exception ex)
        {
            AddBotText($"Something went wrong: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> IsValidLink(string url)
    {
        try
        {
         using var httpClient = new HttpClient();
            var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            return response.IsSuccessStatusCode;   
        }
        catch
        {
            return false;
        }
    }

    static void ReplaceItems<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source) target.Add(item);
    }
}

public enum ConversationStep { None, Destination, Dates, TripType, Interests, Building, Done }
