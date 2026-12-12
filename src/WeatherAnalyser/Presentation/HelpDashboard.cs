using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private const string RepositoryUrl = "https://github.com/Wolodymyr01/WeatherAnalyser";
    private const string ReleasesUrl = "https://github.com/Wolodymyr01/WeatherAnalyser/releases";
    private const string IssuesUrl = "https://github.com/Wolodymyr01/WeatherAnalyser/issues";

    private sealed record HelpTopic(string Id, string TitleKey, Func<HelpCard[]> BuildCards);
    private sealed record HelpCard(
        string TitleKey,
        string BodyKey,
        string? ActionLabelKey = null,
        Action? Action = null,
        ScaleLegendKind? Legend = null,
        string? StepsKey = null,
        string? TipKey = null);

    internal static ReleaseHistoryDocument? ReleaseHistoryOverride { get; set; }

    private HelpTopic[] helpTopics = [];
    private bool updatingHelp;

    private void InitializeHelp()
    {
        helpTopics =
        [
            new("quickstart", "HelpTopicQuickStart", () =>
            [
                new("HelpQsStep1Title", "HelpQsStep1Body", "HelpActionFocusSearch", () =>
                {
                    if (SidebarBorder.Visibility != Visibility.Visible) ToggleSidebarClicked(this, new RoutedEventArgs());
                    SidebarCitiesMode.IsChecked = true;
                    CityQuery.Focus();
                }, null, "HelpQsStep1Steps", "HelpQsStep1Tip"),
                new("HelpQsStep2Title", "HelpQsStep2Body", "HelpActionOpenSettings", () =>
                {
                    if (SidebarBorder.Visibility != Visibility.Visible) ToggleSidebarClicked(this, new RoutedEventArgs());
                    SidebarSettingsMode.IsChecked = true;
                }, null, "HelpQsStep2Steps", "HelpQsStep2Tip"),
                new("HelpQsStep3Title", "HelpQsStep3Body", "HelpActionOpenTemp", () => DashboardTabs.SelectedItem = TemperatureTab,
                    null, "HelpQsStep3Steps", "HelpQsStep3Tip"),
                new("HelpScaleCelsiusTitle", "HelpScaleCelsiusBody", null, null, ScaleLegendKind.Celsius),
                new("HelpScaleDeltaTitle", "HelpScaleDeltaBody", null, null, ScaleLegendKind.Delta),
                new("HelpScaleCorrTitle", "HelpScaleCorrBody", null, null, ScaleLegendKind.Correlation)
            ]),
            new("climate", "HelpTopicClimate", () =>
            [
                new("TabTemperature", "HelpClimateTempBody", "HelpActionOpenTemp", () => DashboardTabs.SelectedItem = TemperatureTab,
                    null, "HelpClimateTempSteps", "HelpClimateTempTip"),
                new("TabPrecipitation", "HelpClimatePrecipBody", "HelpActionOpenPrecip", () =>
                {
                    DashboardTabs.SelectedItem = PrecipitationTab;
                    PrecipitationModeButton.IsChecked = true;
                }, null, "HelpClimatePrecipSteps", "HelpClimatePrecipTip"),
                new("OptionalGroups", "HelpClimateOptionalBody", "HelpActionOpenSettings", () =>
                {
                    if (SidebarBorder.Visibility != Visibility.Visible) ToggleSidebarClicked(this, new RoutedEventArgs());
                    SidebarSettingsMode.IsChecked = true;
                }, null, "HelpClimateOptionalSteps")
            ]),
            new("risk", "HelpTopicRisk", () =>
            [
                new("SubThresholds", "HelpRiskThresholdsBody", "HelpActionOpenThresholds", () =>
                {
                    DashboardTabs.SelectedItem = RiskTab;
                    RiskThresholdsMode.IsChecked = true;
                }, null, "HelpRiskThresholdsSteps", "HelpRiskThresholdsTip"),
                new("SubProbabilities", "HelpRiskProbBody", "HelpActionOpenProb", () =>
                {
                    DashboardTabs.SelectedItem = RiskTab;
                    RiskProbabilitiesMode.IsChecked = true;
                }, null, "HelpRiskProbSteps", "HelpRiskProbTip"),
                new("ExtremesTab", "HelpRiskExtremesBody", "HelpActionOpenExtremes", () =>
                {
                    DashboardTabs.SelectedItem = RiskTab;
                    RiskExtremesMode.IsChecked = true;
                }, null, "HelpRiskExtremesSteps")
            ]),
            new("statistics", "HelpTopicStats", () =>
            [
                new("SubCorrelation", "HelpStatsCorrBody", "HelpActionOpenCorr", () =>
                {
                    DashboardTabs.SelectedItem = StatisticsTab;
                    CorrelationModeButton.IsChecked = true;
                }, null, "HelpStatsCorrSteps", "HelpStatsCorrTip"),
                new("SubDistributions", "HelpStatsDistBody", "HelpActionOpenDist", () =>
                {
                    DashboardTabs.SelectedItem = StatisticsTab;
                    DistributionsModeButton.IsChecked = true;
                }, null, "HelpStatsDistSteps"),
                new("SubTrends", "HelpStatsTrendsBody", "HelpActionOpenTrends", () =>
                {
                    DashboardTabs.SelectedItem = StatisticsTab;
                    TrendsModeButton.IsChecked = true;
                }, null, "HelpStatsTrendsSteps", "HelpStatsTrendsTip")
            ]),
            new("explore", "HelpTopicExplore", () =>
            [
                new("TabExploreRank", "HelpExploreRankBody", "HelpActionOpenExplore", () =>
                {
                    DashboardTabs.SelectedItem = RankingsTab;
                    ExploreMetricsMode.IsChecked = true;
                }, null, "HelpExploreRankSteps", "HelpExploreRankTip"),
                new("TabTravelComfort", "HelpTravelComfortBody", "HelpActionOpenTravel", () =>
                {
                    DashboardTabs.SelectedItem = TravelComfortTab;
                    TravelPlannerMode.IsChecked = true;
                }, null, "HelpTravelComfortSteps", "HelpTravelComfortTip"),
                new("DataAndCache", "HelpDataCacheBody", "HelpActionOpenCache", () => SetCacheViewOpen(true),
                    null, "HelpDataCacheSteps")
            ]),
            new("glossary", "HelpTopicGlossary", () =>
            [
                new("HelpGlossEra5Title", "HelpGlossEra5Body"),
                new("HelpGlossWindowTitle", "HelpGlossWindowBody"),
                new("HelpGlossSegmentsTitle", "HelpGlossSegmentsBody"),
                new("HelpGlossAnomLagTitle", "HelpGlossAnomLagBody"),
                new("HelpGlossTrendTitle", "HelpGlossTrendBody"),
                new("HelpGlossParetoTitle", "HelpGlossParetoBody"),
                new("HelpGuideEveningTitle", "HelpGuideEveningBody", "HelpActionOpenTemp", () => DashboardTabs.SelectedItem = TemperatureTab,
                    null, "HelpGuideEveningSteps"),
                new("HelpGuideTravelTitle", "HelpGuideTravelBody", "HelpActionOpenTravel", () =>
                {
                    DashboardTabs.SelectedItem = TravelComfortTab;
                    TravelPlannerMode.IsChecked = true;
                }, null, "HelpGuideTravelSteps"),
                new("HelpGuideDelayTitle", "HelpGuideDelayBody", "HelpActionOpenCorr", () =>
                {
                    DashboardTabs.SelectedItem = StatisticsTab;
                    CorrelationModeButton.IsChecked = true;
                }, null, "HelpGuideDelaySteps")
            ]),
            new("whatsnew", "HelpTopicWhatsNew", () => [])
        ];
        UpdateVersionBadge();
        RefreshHelpContent();
    }

    private void UpdateVersionBadge()
    {
        if (AppVersionBadge is null) return;
        AppVersionBadge.Content = $"v{ProductVersion.PublicVersion}";
        AppVersionBadge.ToolTip = UiText.Format("VersionBadgeTooltip", ProductVersion.InformationalVersion);
        System.Windows.Automation.AutomationProperties.SetName(
            AppVersionBadge, UiText.Format("VersionBadgeAccessible", ProductVersion.PublicVersion));
    }

    private void OpenWhatsNewClicked(object sender, RoutedEventArgs e) => OpenWhatsNewSection();

    internal void OpenWhatsNewSection()
    {
        SetCacheViewOpen(false);
        DashboardTabs.SelectedItem = HelpTab;
        if (HelpSearchBox is not null && !string.IsNullOrEmpty(HelpSearchBox.Text))
            HelpSearchBox.Text = "";
        var idx = Array.FindIndex(helpTopics, t => t.Id == "whatsnew");
        if (idx >= 0 && HelpSectionList is not null)
        {
            HelpSectionList.SelectedIndex = idx;
            RenderHelpCards();
        }
    }

    private void RefreshHelpContent()
    {
        UpdateVersionBadge();
        if (HelpSectionList is null) return;
        updatingHelp = true;
        try
        {
            var selectedIndex = Math.Max(0, HelpSectionList.SelectedIndex);
            HelpSectionList.ItemsSource = helpTopics.Select(t => UiText.Get(t.TitleKey)).ToArray();
            HelpSectionList.SelectedIndex = Math.Min(selectedIndex, helpTopics.Length - 1);
        }
        finally { updatingHelp = false; }
        RenderHelpCards();
    }

    private void HelpSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingHelp) RenderHelpCards();
    }

    private void HelpSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!updatingHelp) RenderHelpCards();
    }

    private void RenderHelpCards()
    {
        if (HelpContentPanel is null || helpTopics.Length == 0) return;
        HelpContentPanel.Children.Clear();
        var query = HelpSearchBox?.Text.Trim() ?? "";
        var idx = Math.Clamp(HelpSectionList.SelectedIndex, 0, helpTopics.Length - 1);

        if (query.Length == 0 && helpTopics[idx].Id == "whatsnew")
        {
            HelpContentPanel.Children.Add(BuildAboutCard());
            RenderReleaseHistoryCards(query: "");
            return;
        }

        var cards = new List<HelpCard>();

        if (query.Length > 0)
        {
            foreach (var topic in helpTopics)
            {
                foreach (var card in topic.BuildCards())
                {
                    var title = UiText.Get(card.TitleKey);
                    var body = UiText.Get(card.BodyKey);
                    var steps = card.StepsKey is null ? "" : UiText.Get(card.StepsKey);
                    var tip = card.TipKey is null ? "" : UiText.Get(card.TipKey);
                    if (title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                        body.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                        steps.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                        tip.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                        cards.Add(card);
                }
            }
        }
        else
        {
            cards.AddRange(helpTopics[idx].BuildCards());
        }

        var renderedHistoryMatches = query.Length > 0 ? RenderReleaseHistoryCards(query) : 0;

        if (cards.Count == 0 && renderedHistoryMatches == 0)
        {
            HelpContentPanel.Children.Add(new TextBlock
            {
                Text = UiText.Get("HelpNoMatches"),
                Style = (Style)FindResource("Note"),
                Margin = new Thickness(0, 8, 0, 0)
            });
            return;
        }

        foreach (var card in cards)
        {
            var stack = new StackPanel();
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (card.ActionLabelKey is not null && card.Action is not null)
            {
                var action = card.Action;
                var button = new Button
                {
                    Content = UiText.Get(card.ActionLabelKey),
                    Padding = new Thickness(10, 4, 10, 4),
                    MinHeight = 26,
                    FontSize = 12,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                DockPanel.SetDock(button, Dock.Right);
                button.Click += (_, _) => action();
                header.Children.Add(button);
            }
            header.Children.Add(new TextBlock
            {
                Text = UiText.Get(card.TitleKey),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(header);
            stack.Children.Add(new TextBlock
            {
                Text = UiText.Get(card.BodyKey),
                Style = (Style)FindResource("Note"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19
            });

            if (card.StepsKey is not null)
            {
                var rawSteps = UiText.Get(card.StepsKey);
                var lines = rawSteps.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length > 0)
                {
                    var stepsPanel = new StackPanel { Margin = new Thickness(2, 8, 0, 2) };
                    for (var s = 0; s < lines.Length; s++)
                    {
                        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        var badgeText = new TextBlock
                        {
                            Text = (s + 1).ToString(),
                            FontSize = 10.5,
                            FontWeight = FontWeights.SemiBold,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                        var badge = new Border
                        {
                            Width = 18,
                            Height = 18,
                            CornerRadius = new CornerRadius(9),
                            BorderThickness = new Thickness(1),
                            VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(0, 1, 0, 0),
                            Child = badgeText
                        };
                        badge.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
                        badge.SetResourceReference(Border.BorderBrushProperty, "Accent");
                        Grid.SetColumn(badge, 0);
                        row.Children.Add(badge);

                        var stepText = new TextBlock
                        {
                            Text = lines[s],
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 12.5,
                            LineHeight = 18
                        };
                        stepText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                        Grid.SetColumn(stepText, 1);
                        row.Children.Add(stepText);
                        stepsPanel.Children.Add(row);
                    }
                    stack.Children.Add(stepsPanel);
                }
            }

            if (card.TipKey is not null)
            {
                var tipText = new TextBlock
                {
                    Text = UiText.Get(card.TipKey),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    LineHeight = 17.5
                };
                tipText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                var tipBorder = new Border
                {
                    Margin = new Thickness(0, 6, 0, 2),
                    Padding = new Thickness(10, 6, 10, 6),
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Child = tipText
                };
                tipBorder.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
                tipBorder.SetResourceReference(Border.BorderBrushProperty, "Accent");
                stack.Children.Add(tipBorder);
            }

            if (card.Legend is { } kind)
            {
                stack.Children.Add(new ColorScaleLegend
                {
                    Kind = kind,
                    Width = 280,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 0)
                });
            }
            HelpContentPanel.Children.Add(new Border
            {
                Style = (Style)FindResource("KpiCard"),
                Margin = new Thickness(0, 0, 0, 10),
                Child = stack
            });
        }

        if (query.Length == 0)
        {
            HelpContentPanel.Children.Add(BuildAboutCard(compact: true));
        }
    }

    private Border BuildAboutCard(bool compact = false)
    {
        var aboutStack = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

        if (compact)
        {
            var whatsNewBtn = new Button
            {
                Content = UiText.Get("AboutOpenWhatsNew"),
                Padding = new Thickness(10, 4, 10, 4),
                MinHeight = 26,
                FontSize = 12,
                Margin = new Thickness(10, 0, 0, 0)
            };
            DockPanel.SetDock(whatsNewBtn, Dock.Right);
            whatsNewBtn.Click += (_, _) => OpenWhatsNewSection();
            header.Children.Add(whatsNewBtn);
        }
        else
        {
            var copyBtn = new Button
            {
                Content = UiText.Get("AboutCopyDetails"),
                Padding = new Thickness(10, 4, 10, 4),
                MinHeight = 26,
                FontSize = 12,
                Margin = new Thickness(10, 0, 0, 0)
            };
            DockPanel.SetDock(copyBtn, Dock.Right);
            copyBtn.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(FormatAboutDiagnosticsText());
                    copyBtn.Content = UiText.Get("AboutCopied");
                }
                catch
                {
                    // Clipboard may be locked by another process; ignore gracefully.
                }
            };
            header.Children.Add(copyBtn);
        }

        header.Children.Add(new TextBlock
        {
            Text = UiText.Format("AboutHeading", ProductVersion.PublicVersion),
            FontSize = compact ? 14 : 15.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        aboutStack.Children.Add(header);

        aboutStack.Children.Add(new TextBlock
        {
            Text = FormatAboutVersionSummary(),
            Style = (Style)FindResource("Note"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19
        });

        if (!compact)
        {
            var commitDisplay = string.IsNullOrWhiteSpace(ProductVersion.CommitSha)
                ? UiText.Get("AboutLocalBuild")
                : ProductVersion.CommitSha;

            aboutStack.Children.Add(new TextBlock
            {
                Text = UiText.Format("AboutBuildDetails",
                    commitDisplay,
                    ProductVersion.MsiProductVersion,
                    AnalysisStore.CurrentVersion),
                Style = (Style)FindResource("Note"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 19,
                Margin = new Thickness(0, 4, 0, 8)
            });

            var linksBlock = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
            AddExternalLink(linksBlock, UiText.Get("AboutLinkRepository"), RepositoryUrl);
            linksBlock.Inlines.Add(new Run(" · "));
            AddExternalLink(linksBlock, UiText.Get("AboutLinkReleases"), ReleasesUrl);
            linksBlock.Inlines.Add(new Run(" · "));
            AddExternalLink(linksBlock, UiText.Format("AboutLinkThisRelease", $"v{ProductVersion.PublicVersion}"),
                $"{ReleasesUrl}/tag/v{ProductVersion.PublicVersion}");
            linksBlock.Inlines.Add(new Run(" · "));
            AddExternalLink(linksBlock, UiText.Get("AboutLinkIssues"), IssuesUrl);
            aboutStack.Children.Add(linksBlock);
        }

        return new Border
        {
            Style = (Style)FindResource("KpiCard"),
            Margin = new Thickness(0, 2, 0, 10),
            Child = aboutStack
        };
    }

    private void AddExternalLink(TextBlock target, string label, string uri)
    {
        var link = new Hyperlink(new Run(label)) { NavigateUri = new Uri(uri) };
        link.RequestNavigate += SourceClicked;
        target.Inlines.Add(link);
    }

    private int RenderReleaseHistoryCards(string query)
    {
        var doc = ReleaseHistoryOverride ?? ReleaseHistoryStore.TryLoadFromApplicationDirectory();
        if (doc is null || doc.Releases.Count == 0)
        {
            if (query.Length == 0)
            {
                HelpContentPanel.Children.Add(new Border
                {
                    Style = (Style)FindResource("KpiCard"),
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = new TextBlock
                    {
                        Text = UiText.Get("WhatsNewUnavailable"),
                        Style = (Style)FindResource("Note"),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            return 0;
        }

        var count = 0;
        if (query.Length == 0)
        {
            HelpContentPanel.Children.Add(new TextBlock
            {
                Text = UiText.Get("WhatsNewSectionTitle"),
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, 4, 0, 8)
            });
        }

        foreach (var release in doc.Releases)
        {
            var matchedCategories = new List<(ChangelogCategory Category, string[] Items)>();
            foreach (var category in ReleaseHistoryStore.OrderedCategories)
            {
                var items = release.Categories.ForCategory(category);
                if (items.Count == 0) continue;
                var filtered = query.Length == 0
                    ? items.ToArray()
                    : items.Where(i => i.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                                       release.TagName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
                if (filtered.Length > 0)
                    matchedCategories.Add((category, filtered));
            }

            if (query.Length > 0 && matchedCategories.Count == 0)
                continue;

            var cardStack = new StackPanel();
            var headerRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            headerRow.Children.Add(new TextBlock
            {
                Text = release.TagName,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (string.Equals(release.Version, ProductVersion.PublicVersion, StringComparison.OrdinalIgnoreCase))
            {
                var badgeText = new TextBlock
                {
                    Text = UiText.Get("WhatsNewCurrentBadge"),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold
                };
                badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                var currentBadge = new Border
                {
                    Margin = new Thickness(8, 0, 0, 0),
                    Padding = new Thickness(7, 1, 7, 1),
                    CornerRadius = new CornerRadius(9),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = badgeText
                };
                currentBadge.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
                currentBadge.SetResourceReference(Border.BorderBrushProperty, "Accent");
                headerRow.Children.Add(currentBadge);
            }

            var metaParts = new List<string>();
            if (release.ReleasedUtc is { } releasedUtc)
                metaParts.Add(releasedUtc.UtcDateTime.ToString("d", CultureInfo.CurrentCulture));
            if (!string.IsNullOrWhiteSpace(release.CommitSha))
            {
                var shortSha = release.CommitSha.Length > 7 ? release.CommitSha[..7] : release.CommitSha;
                metaParts.Add(shortSha);
            }
            if (metaParts.Count > 0)
            {
                headerRow.Children.Add(new TextBlock
                {
                    Text = " · " + string.Join(" · ", metaParts),
                    Style = (Style)FindResource("Note"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 0)
                });
            }
            cardStack.Children.Add(headerRow);

            if (matchedCategories.Count == 0)
            {
                cardStack.Children.Add(new TextBlock
                {
                    Text = UiText.Get("WhatsNewNoEntries"),
                    Style = (Style)FindResource("Note"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                foreach (var (category, items) in matchedCategories)
                {
                    cardStack.Children.Add(new TextBlock
                    {
                        Text = UiText.Get($"WhatsNewCategory{category}"),
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 6, 0, 3)
                    });
                    foreach (var entry in items)
                    {
                        var row = new Grid { Margin = new Thickness(4, 0, 0, 3) };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var bullet = new TextBlock { Text = "•", FontSize = 12.5 };
                        bullet.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                        Grid.SetColumn(bullet, 0);
                        row.Children.Add(bullet);
                        var text = new TextBlock
                        {
                            Text = entry,
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 12.5,
                            LineHeight = 18
                        };
                        text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                        Grid.SetColumn(text, 1);
                        row.Children.Add(text);
                        cardStack.Children.Add(row);
                    }
                }
            }

            HelpContentPanel.Children.Add(new Border
            {
                Style = (Style)FindResource("KpiCard"),
                Margin = new Thickness(0, 0, 0, 10),
                Child = cardStack
            });
            count++;
        }

        return count;
    }

    internal static string FormatAboutVersionSummary() =>
        $"Version {ProductVersion.InformationalVersion} · Assembly {ProductVersion.AssemblyVersion} · " +
        $"Manifest schema v{AnalysisManifest.CurrentSchemaVersion} · Ranking algorithm v{AnalyticalCache.RankingAlgorithmVersion}";

    internal static string FormatAboutDiagnosticsText()
    {
        var commit = string.IsNullOrWhiteSpace(ProductVersion.CommitSha) ? "local" : ProductVersion.CommitSha;
        return $"WeatherAnalyser {ProductVersion.InformationalVersion}\n" +
               $"Commit: {commit}\n" +
               $"Assembly: {ProductVersion.AssemblyVersion}\n" +
               $"MSI ProductVersion: {ProductVersion.MsiProductVersion}\n" +
               $"Saved analysis schema: v{AnalysisStore.CurrentVersion}\n" +
               $"Manifest schema: v{AnalysisManifest.CurrentSchemaVersion}\n" +
               $"Ranking algorithm: v{AnalyticalCache.RankingAlgorithmVersion}\n" +
               $"Archive formats: era5-v2, era5-land-v1";
    }
}
