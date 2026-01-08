using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.ComponentModel; 
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Maps;
using Microsoft.Maui.Maps;
using MauiMap = Microsoft.Maui.Controls.Maps.Map;
using Microsoft.Maui.Devices.Sensors;
using Microsoft.Extensions.DependencyInjection;
using Syncfusion.Maui.AIAssistView;
using Syncfusion.Maui.Toolkit.BottomSheet;
using Syncfusion.Maui.Calendar;
using Syncfusion.Maui.Toolkit.Chips;
using TravelPlanner.Models;
using TravelPlanner.ViewModels;

namespace TravelPlanner;

public partial class MainPage : ContentPage
{
    private readonly TravelPlannerViewModel _vm;
    private TravelPlanner.Services.OpenAIServices? _openAI;
    private bool _drawerOpen = false;
    private double AssistViewHeight;

    // Helpers to resolve device-specific elements (Phone vs Desktop)
    private MauiMap? MainMapControl => MainMapDesktop ?? MainMap;
    private Grid? RightDrawerControl => RightDrawerDesktop ?? RightDrawer;
    private Frame? HamburgerFrameControl => HamburgerFrameDesktop ?? HamburgerFrame;
    private MauiMap? SummaryMapControl => SummaryMapDesktop ?? SummaryMap;
    private Grid? DatePopupOverlayControl => DatePopupOverlayDesktop ?? DatePopupOverlay;
    private SfCalendar? TripCalendarControl => TripCalendarDesktop ?? TripCalendar;

    public ICommand AssistRequestCommand { get; }

    // Parameterless constructor to support XAML instantiation (Shell DataTemplates)
    public MainPage() : this(ResolveViewModel()) { }

    private static TravelPlannerViewModel ResolveViewModel()
    {
        var services = Application.Current?.Handler?.MauiContext?.Services;
        if (services == null)
            throw new InvalidOperationException("Service provider is not available.");
        var vm = services.GetService<TravelPlannerViewModel>();
        if (vm == null)
            throw new InvalidOperationException("TravelPlannerViewModel is not registered.");
        return vm;
    }

    public MainPage(TravelPlannerViewModel vm)
    {
        // Initialize command BEFORE InitializeComponent so XAML binding has a valid command instance
        AssistRequestCommand = new Command<object>(async _ => await ExecuteAssistRequestAsync());

        // Set BindingContext BEFORE InitializeComponent so bindings resolve during XAML load
        _vm = vm;
        BindingContext = _vm;
        InitializeComponent();

        // React to Destination changes to update the main map
        _vm.PropertyChanged += Vm_PropertyChanged;

        // React to TopPlaces changes to keep summary map in sync
        _vm.TopPlaces.CollectionChanged += OnTopPlacesChanged;

        // Resolve OpenAI service from DI (fallback to direct instance if DI not ready)
        _openAI = Application.Current?.Handler?.MauiContext?.Services?.GetService<TravelPlanner.Services.OpenAIServices>()
                  ?? new TravelPlanner.Services.OpenAIServices();

        var chennai = new Location(13.0827, 80.2707);
        MainMapControl?.MoveToRegion(MapSpan.FromCenterAndRadius(chennai, Distance.FromKilometers(25)));

        // Ensure drawer is initially closed and off-screen
        _drawerOpen = false;
        this.Loaded += async (_, __) =>
        {
            try
            {
                var isDesktop = DeviceInfo.Idiom == DeviceIdiom.Desktop || DeviceInfo.Idiom == DeviceIdiom.Tablet;
                var width = isDesktop ? 400 : (this.Width > 0 ? this.Width : (this.Window?.Width ?? 320));
                if (RightDrawerControl != null)
                    RightDrawerControl.TranslationX = width; // place off-screen initially
                if (HamburgerFrameControl != null)
                    HamburgerFrameControl.IsVisible = true;

                // On desktop, start the conversation immediately in the desktop panel
                if (isDesktop)
                {
                    TryStartConversation();
                }
            }
            catch { }
        };

        // Animate floating button subtly using Dispatcher timer
        this.Dispatcher.StartTimer(TimeSpan.FromSeconds(2), () =>
        {
            if (AiButton != null)
            {
                _ = AiButton.ScaleToAsync(1.05, 250, Easing.CubicInOut)
                    .ContinueWith(_ => AiButton.ScaleToAsync(1.00, 250, Easing.CubicInOut));
            }
            return true;
        });

        // Ensure the conversation starts early
        TryStartConversation();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        // Enforce future-only dates (no today)
        try
        {
            if (TripCalendarControl != null)
                TripCalendarControl.MinimumDate = DateTime.Today.AddDays(1);
        }
        catch { }

        // Fallback: start the conversation if it hasn't yet
        TryStartConversation();
    }

    private void OnTopPlacesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ = UpdateSummaryMapPinsAsync();
    }

    private async Task UpdateSummaryMapPinsAsync()
    {
        try
        {
            if (SummaryMapControl == null || _vm == null) return;

            // Clear existing pins
            SummaryMapControl.Pins.Clear();

            var locs = new List<Location>();
            foreach (var place in _vm.TopPlaces)
            {
                if (place == null) continue;
                Location? loc = null;
                if (place.Latitude.HasValue && place.Longitude.HasValue)
                {
                    loc = new Location(place.Latitude.Value, place.Longitude.Value);
                }
                else if (!string.IsNullOrWhiteSpace(place.Address))
                {
                    try
                    {
                        var results = await Geocoding.GetLocationsAsync(place.Address);
                        var first = results?.FirstOrDefault();
                        if (first != null)
                        {
                            loc = new Location(first.Latitude, first.Longitude);
                        }
                    }
                    catch { }
                }

                if (loc != null)
                {
                    locs.Add(loc);
                    SummaryMapControl.Pins.Add(new Pin
                    {
                        Label = string.IsNullOrWhiteSpace(place.Name) ? "Place" : place.Name,
                        Address = place.Address,
                        Location = loc
                    });
                }
            }

            // Adjust viewport
            if (locs.Count > 0)
            {
                var minLat = locs.Min(l => l.Latitude);
                var maxLat = locs.Max(l => l.Latitude);
                var minLon = locs.Min(l => l.Longitude);
                var maxLon = locs.Max(l => l.Longitude);
                var center = new Location((minLat + maxLat) / 2.0, (minLon + maxLon) / 2.0);

                // Rough radius based on max delta
                var latDeltaKm = (maxLat - minLat) * 111.0; // ~111km per degree latitude
                var lonDeltaKm = (maxLon - minLon) * 111.0 * Math.Cos(center.Latitude * Math.PI / 180.0);
                var radiusKm = Math.Max(2.0, Math.Max(latDeltaKm, lonDeltaKm) / 2.0 + 1.0);

                SummaryMapControl.MoveToRegion(MapSpan.FromCenterAndRadius(center, Distance.FromKilometers(radiusKm)));
            }
        }
        catch { }
    }

    private void TryStartConversation()
    {
        if (_vm != null && _vm.AssistItems.Count == 0)
        {
            if (_vm.StartConversationCommand.CanExecute(null))
                _vm.StartConversationCommand.Execute(null);
        }
    }

    private async void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        try
        {
            if (e.PropertyName == nameof(TravelPlannerViewModel.Destination))
            {
                await UpdateMainMapForDestinationAsync();
            }
            else if (e.PropertyName == nameof(TravelPlannerViewModel.Step))
            {
                // Disable composer once trip plan is generated and open drawer
                if (BindingContext is TravelPlannerViewModel vm)
                {
                    bool isDone = vm.Step == ConversationStep.Done;
                    
                    // Disable both mobile and desktop AssistViews
                    if (AssistView != null)
                        AssistView.IsEnabled = !isDone;
                    if (DesktopAssistView != null)
                        DesktopAssistView.IsEnabled = !isDone;

                    if (isDone)
                    {
                        // Open the right drawer to show the summary automatically
                        await EnsureDrawerOpenAsync();
                    }
                }
            }
        }
        catch { }
    }

    private void OnStateChanged(object sender, StateChangedEventArgs args)
    {
        Console.WriteLine($"Dynamic height while dragging: {args.NewState}");
        if(args.NewState == BottomSheetState.HalfExpanded)
        {
            AiButton.TranslateToAsync(0, -400, 250, Easing.CubicOut);
        }
        if (args.NewState == BottomSheetState.Hidden)
        {
            AiButton.TranslateToAsync(0, -10, 250, Easing.CubicOut);
        }
        if (args.NewState == BottomSheetState.Collapsed)
        {
            AiButton.TranslateToAsync(0, -100, 250, Easing.CubicOut);
        }
        AssistViewHeight = BottomSheet.Bounds.Height - 300;
        _ = UpdateSummaryMapPinsAsync();
    }

    private void OnAiButtonTapped(object sender, TappedEventArgs e)
    {
        // Toggle bottom sheet
        BottomSheet.IsOpen = !BottomSheet.IsOpen;
        if (BottomSheet.IsOpen)
        {
            // Ensure conversation has started (mobile only)
            if (BindingContext is TravelPlannerViewModel vm && vm.AssistItems.Count == 0)
            {
                if (vm.StartConversationCommand.CanExecute(null))
                    vm.StartConversationCommand.Execute(null);
            }
            if (AiButton != null)
                _ = AiButton.TranslateToAsync(0, -400, 250, Easing.CubicOut);
        }
        else
        {
            if (AiButton != null)
                _ = AiButton.TranslateToAsync(0, -10, 250, Easing.CubicOut);
        }
    }

    private async void OnAssistRequest(object sender, RequestEventArgs e)
    {
        await ExecuteAssistRequestAsync();
    }

    private async Task ExecuteAssistRequestAsync()
    {
        try
        {
            // Determine which AssistView to use based on platform
            var isDesktop = DeviceInfo.Idiom == DeviceIdiom.Desktop || DeviceInfo.Idiom == DeviceIdiom.Tablet;
            var activeAssistView = isDesktop ? DesktopAssistView : AssistView;
            
            var text = activeAssistView?.InputText;
            if (string.IsNullOrWhiteSpace(text))
                return;

            // SfAIAssistView will already add the user request item and clear editor.
            if (activeAssistView != null) activeAssistView.InputText = string.Empty;

            // If we are in the guided conversation flow, route the input to the ViewModel, not to the LLM.
            if (BindingContext is TravelPlannerViewModel vm)
            {
                if (vm.Step is ConversationStep.Destination or ConversationStep.Dates or ConversationStep.TripType or ConversationStep.Interests)
                {
                    // Important: yield to let SfAIAssistView append the user's message first,
                    // so our predefined follow-up appears AFTER the user's message.
                    await Task.Yield();
                    await Task.Delay(10);

                    if (vm.HandleUserInputCommand.CanExecute(text))
                        vm.HandleUserInputCommand.Execute(text);
                    return; // Stop here; follow-up questions are asked by the ViewModel
                }
            }

            // Otherwise, fall back to generic AI chat for ad-hoc questions
            var systemPrompt = "You are a helpful travel assistant. Reply concisely.";

            _openAI ??= Application.Current?.Handler?.MauiContext?.Services?.GetService<TravelPlanner.Services.OpenAIServices>()
                       ?? new TravelPlanner.Services.OpenAIServices();

            var reply = await _openAI.GetRawResponseAsync(systemPrompt, text);
            if (string.IsNullOrWhiteSpace(reply)) reply = "Sorry, I couldn't find an answer.";

            _vm?.AssistItems.Add(new AssistItem { Text = reply, IsRequested = false });
        }
        catch (Exception ex)
        {
            _vm?.AssistItems.Add(new AssistItem { Text = $"Error: {ex.Message}", IsRequested = false });
        }
    }

    private async void OnDrawerToggle(object sender, TappedEventArgs e)
    {
        await ToggleDrawerAsync();
    }

    private async void OnDrawerButtonClicked(object sender, EventArgs e)
    {
        await ToggleDrawerAsync();
    }

    private void OnRestartTripClicked(object sender, EventArgs e)
    {
        try
        {
            if (BindingContext is not TravelPlannerViewModel vm)
                return;

            // Reset all state
            vm.AssistItems.Clear();
            vm.TopPlaces.Clear();
            vm.Hotels.Clear();
            vm.FoodSpots.Clear();
            vm.Destination = string.Empty;
            vm.StartDate = null;
            vm.EndDate = null;
            vm.TripType = string.Empty;
            vm.Interests.Clear();
            vm.DestinationSummary = string.Empty;
            vm.ConsolidatedDetails = string.Empty;
            vm.ValidationMessage = string.Empty;

            // Clear maps
            MainMapControl?.Pins.Clear();
            SummaryMapControl?.Pins.Clear();

            // Start conversation again
            if (vm.StartConversationCommand.CanExecute(null))
                vm.StartConversationCommand.Execute(null);

            // Re-enable both composers explicitly
            if (AssistView != null)
                AssistView.IsEnabled = true;
            if (DesktopAssistView != null)
                DesktopAssistView.IsEnabled = true;
        }
        catch { }
    }

    private async Task ToggleDrawerAsync()
    {
        var isDesktop = DeviceInfo.Idiom == DeviceIdiom.Desktop || DeviceInfo.Idiom == DeviceIdiom.Tablet;
        var drawerWidth = isDesktop ? 400 : (this.Width > 0 ? this.Width : (this.Window?.Width ?? 320));
        
        if (_drawerOpen)
        {
            _drawerOpen = false;
            if (RightDrawerControl != null)
                await RightDrawerControl.TranslateToAsync(drawerWidth, 0, 250, Easing.CubicOut);
            if (HamburgerFrameControl != null)
                HamburgerFrameControl.IsVisible = true;
        }
        else
        {
            _drawerOpen = true;
            if (HamburgerFrameControl != null)
                HamburgerFrameControl.IsVisible = false;
            if (RightDrawerControl != null)
                await RightDrawerControl.TranslateToAsync(0, 0, 250, Easing.CubicOut);
        }
    }

    private async Task EnsureDrawerOpenAsync()
    {
        try
        {
            if (_drawerOpen) return;
            _drawerOpen = true;
            if (HamburgerFrameControl != null) HamburgerFrameControl.IsVisible = false;
            if (RightDrawerControl != null)
                await RightDrawerControl.TranslateToAsync(0, 0, 250, Easing.CubicOut);
        }
        catch { }
    }

    private void OnCalendarSelectionChanged(object? sender, CalendarSelectionChangedEventArgs e)
    {
        try
        {
            if (BindingContext is not TravelPlannerViewModel vm)
                return;

            var range = TripCalendarControl?.SelectedDateRange;
            var start = range?.StartDate;
            var end = range?.EndDate;
            if (!start.HasValue || !end.HasValue)
                return;

            var min = DateTime.Today.AddDays(1);
            if (start.Value.Date < min || end.Value.Date < min || end.Value.Date <= start.Value.Date)
                return;

            var sText = start.Value.ToString("yyyy-MM-dd");
            var eText = end.Value.ToString("yyyy-MM-dd");

            // Add as user requests first so they appear before the next bot prompt
            vm.AssistItems.Add(new AssistItem { Text = $"Start: {sText} \n End: {eText}", IsRequested = true });

            if (vm.HandleUserInputCommand.CanExecute(sText))
                vm.HandleUserInputCommand.Execute(sText);
            if (vm.HandleUserInputCommand.CanExecute(eText))
                vm.HandleUserInputCommand.Execute(eText);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OnCalendarSelectionChanged error: {ex}");
        }
    }

    private void OnTripTypeTapped(object? sender, TappedEventArgs e)
    {
        try
        {
            if (BindingContext is not TravelPlannerViewModel vm)
                return;
            var text = e?.Parameter as string;
            if (string.IsNullOrWhiteSpace(text))
                return;

            // Add the selected trip type as a user request before the follow-up bot prompt
            vm.AssistItems.Add(new AssistItem { Text = text, IsRequested = true });

            if (vm.HandleUserInputCommand.CanExecute(text))
                vm.HandleUserInputCommand.Execute(text);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OnTripTypeTapped error: {ex}");
        }
    }

    private async Task UpdateMainMapForDestinationAsync()
    {
        try
        {
            if (_vm == null || string.IsNullOrWhiteSpace(_vm.Destination) || MainMapControl == null)
                return;

            var results = await Geocoding.GetLocationsAsync(_vm.Destination);
            var first = results?.FirstOrDefault();
            if (first == null) return;

            var destLocation = new Location(first.Latitude, first.Longitude);

            // Update pins
            MainMapControl.Pins.Clear();
            MainMapControl.Pins.Add(new Pin
            {
                Label = _vm.Destination,
                Address = _vm.Destination,
                Location = destLocation
            });

            // Zoom in around destination (e.g., 5 km radius)
            MainMapControl.MoveToRegion(MapSpan.FromCenterAndRadius(destLocation, Distance.FromKilometers(5)));
        }
        catch { }
    }

    // private void OnInterestsDoneClicked(object? sender, EventArgs e)
    // {
    //     try
    //     {
    //         if (BindingContext is not TravelPlannerViewModel vm)
    //             return;
    //         if (InterestsChips == null)
    //             return;

    //         var texts = new List<string>();
    //         foreach (var item in InterestsChips.Items)
    //         {
    //             if (item is SfChip chip && chip.IsSelected)
    //             {
    //                 if (!string.IsNullOrWhiteSpace(chip.Text))
    //                     texts.Add(chip.Text);
    //             }
    //         }
    //         if (texts.Count == 0)
    //             return;

    //         var input = string.Join(", ", texts);

    //         // Add the selected interests as a user request before the follow-up bot prompt
    //         vm.AssistItems.Add(new AssistItem { Text = input, IsRequested = true });

    //         if (vm.HandleUserInputCommand.CanExecute(input))
    //             vm.HandleUserInputCommand.Execute(input);
    //     }
    //     catch (Exception ex)
    //     {
    //         System.Diagnostics.Debug.WriteLine($"OnInterestsDoneClicked error: {ex}");
    //     }
    // }
}
