using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Components.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Localization;

/// <summary>
/// XD01-488 — <see cref="LocalizedComponentBase"/> subscribes to <see cref="IJsonStringLocalizer.LocalizationChanged"/>
/// before <c>OnInitialized</c>, so a component overriding <c>OnInitialized</c> without calling the base still
/// re-renders when translations load; the subscription is made once and released on dispose.
/// </summary>
public sealed class LocalizedComponentBaseTests : BunitContext
{
    private readonly LoadableLocalizer _localizer = new();

    public LocalizedComponentBaseTests() =>
        Services.AddSingleton<IJsonStringLocalizer>(_localizer);

    [Fact]
    public void OnInitialized_without_base_call_rerenders_when_translations_load()
    {
        var cut = Render<NoBaseCallComponent>();

        cut.Markup.Should().Contain("greeting").And.NotContain("Hola");
        _localizer.SubscriberCount.Should().Be(1);

        _localizer.Load(new Dictionary<string, string>(StringComparer.Ordinal) { ["greeting"] = "Hola" });

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Hola"));
        _localizer.SubscriberCount.Should().Be(1);
    }

    [Fact]
    public void OnInitialized_with_base_call_keeps_one_subscription_and_rerenders()
    {
        var cut = Render<BaseCallComponent>();

        cut.Markup.Should().Contain("greeting").And.NotContain("Hola");
        _localizer.SubscriberCount.Should().Be(1);

        _localizer.Load(new Dictionary<string, string>(StringComparer.Ordinal) { ["greeting"] = "Hola" });

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Hola"));
        _localizer.SubscriberCount.Should().Be(1);
    }

    [Fact]
    public void Setting_parameters_again_keeps_exactly_one_subscriber()
    {
        var cut = Render<NoBaseCallComponent>(p => p.Add(c => c.Suffix, "a"));

        cut.Render(p => p.Add(c => c.Suffix, "b"));
        cut.Render(p => p.Add(c => c.Suffix, "c"));

        cut.Markup.Should().Contain("c");
        _localizer.SubscriberCount.Should().Be(1);
    }

    [Fact]
    public async Task Disposing_the_context_leaves_no_subscribers()
    {
        _ = Render<NoBaseCallComponent>();
        _ = Render<BaseCallComponent>();
        _localizer.SubscriberCount.Should().Be(2);

        await DisposeAsync();

        _localizer.SubscriberCount.Should().Be(0);
    }

    [Fact]
    public void Removing_the_component_leaves_no_subscribers()
    {
        var host = Render<ToggleHost>();
        _localizer.SubscriberCount.Should().Be(1);

        host.Render(p => p.Add(c => c.Show, false));

        _localizer.SubscriberCount.Should().Be(0);
    }

    private sealed class NoBaseCallComponent : LocalizedComponentBase
    {
        [Parameter] public string? Suffix { get; set; }

        protected override void OnInitialized()
        {
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "span");
            builder.AddContent(1, L["greeting"] + Suffix);
            builder.CloseElement();
        }
    }

    private sealed class BaseCallComponent : LocalizedComponentBase
    {
        protected override void OnInitialized() => base.OnInitialized();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "span");
            builder.AddContent(1, L["greeting"]);
            builder.CloseElement();
        }
    }

    private sealed class ToggleHost : ComponentBase
    {
        [Parameter] public bool Show { get; set; } = true;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (Show)
                builder.OpenComponent<NoBaseCallComponent>(0);
            if (Show)
                builder.CloseComponent();
        }
    }

    private sealed class LoadableLocalizer : IJsonStringLocalizer
    {
        private Dictionary<string, string> _values = new(StringComparer.Ordinal);
        private EventHandler? _changed;

        public int SubscriberCount => _changed?.GetInvocationList().Length ?? 0;

        public string this[string key] => _values.TryGetValue(key, out var value) ? value : key;

        public string GetString(string key, params object[] args) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, this[key], args);

        public event EventHandler LocalizationChanged
        {
            add => _changed += value;
            remove => _changed -= value;
        }

        public void Load(Dictionary<string, string> values)
        {
            _values = values;
            _changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
