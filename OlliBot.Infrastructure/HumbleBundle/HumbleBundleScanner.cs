using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using OlliBot.Application.HumbleBundle;
using OlliBot.Application.HumbleBundle.Models;
using OlliBot.Domain.Enums;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace OlliBot.Infrastructure.HumbleBundle;
public class HumbleBundleScanner(ILogger<IHumbleBundleScanner> logger, IConfiguration config) : IHumbleBundleScanner
{
    public async Task<IReadOnlyCollection<ScannedHumbleBundle>> ScanAsync(HumbleBundleType bundleType, CancellationToken ct)
    {
        using IPlaywright pw = await Playwright.CreateAsync();
        await using IBrowser browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions()
        {
            Headless = true
        });
        await using IBrowserContext context = await browser.NewContextAsync();
        IPage page = await context.NewPageAsync();

        string type = bundleType switch
        {
            HumbleBundleType.Games => "games",
            HumbleBundleType.Books => "books",
            HumbleBundleType.Software => "software",
            _ => "games"
        };

        await page.GotoAsync("https://www.humblebundle.com/" + type);

        //ILocator bundles = page.Locator("[data-testid='product-card']");
        ILocator bundles = page.GetByTestId("product-card");
        int bundleCount = await bundles.CountAsync();
        if (bundleCount == 0)
        {
            logger.LogWarning("No bundles found for type {BundleType}", bundleType);
            return Array.Empty<ScannedHumbleBundle>();
        }
        logger.LogInformation("Found {BundleCount} bundles of type {BundleType}", bundleCount, bundleType);

        var tasks = new List<Task>();
        int MAX_CONCURRENCY = config.GetValue<int>("HumbleBundleScannerMaxConcurrency", 4);
        var semaphore = new SemaphoreSlim(MAX_CONCURRENCY);

        var humbleBundles = new ConcurrentBag<ScannedHumbleBundle>();

        for (int i = 0; i < bundleCount; i++)
        {
            int index = i;

            tasks.Add(ProcessBundle(bundleType, context, bundles, semaphore, index, humbleBundles));
        }

        await Task.WhenAll(tasks);
        await context.CloseAsync();

        RemoveDuplicateItems(humbleBundles);
        return humbleBundles;
    }

    private void RemoveDuplicateItems(ConcurrentBag<ScannedHumbleBundle> humbleBundles)
    {
        foreach (ScannedHumbleBundle bundle in humbleBundles)
        {
            var seenItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ScannedHumbleBundleTier? tier in bundle.BundleTiers.OrderBy(t => t.Tier))
            {
                tier.HumbleBundleItems = tier.HumbleBundleItems
                    .GroupBy(item => item.ItemName)
                    .Select(g => g.First())
                    .Where(item => seenItems.Add(item.ItemName))
                    .ToList();
            }
        }
    }

    private async Task ProcessBundle(HumbleBundleType bundleType, IBrowserContext context, ILocator bundles, SemaphoreSlim semaphore, int index, ConcurrentBag<ScannedHumbleBundle> humbleBundles)
    {
        await semaphore.WaitAsync();

        ILocator bundle = bundles.Nth(index);
        string bundleName = (await bundle
            .GetByTestId("product-card-footer")
            .GetByTestId("product-link")
            .InnerTextAsync()).Trim();

        logger.LogInformation("Processing bundle {BundleName}", bundleName);

        var humbleBundle = new ScannedHumbleBundle
        {
            Name = bundleName,
            BundleType = bundleType,
        };

        ILocator productLink = bundle
            .GetByTestId("product-card-footer")
            .GetByTestId("product-link");

        string title = (await productLink.InnerTextAsync()).Trim();

        string href = await productLink.GetAttributeAsync("href")
            ?? throw new InvalidOperationException("Bundle URL could not be found.");

        //string href = await bundle.GetByTestId("product-link").GetAttributeAsync("href") ?? throw new Exception();
        try
        {
            await ParseBundle(context, href, humbleBundle);
            humbleBundles.Add(humbleBundle);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error processing bundle {BundleName} at index {Index}", bundleName, index);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private async Task<ScannedHumbleBundle> ParseBundle(IBrowserContext context, string href, ScannedHumbleBundle bundle)
    {
        string bundleUrl = "https://www.humblebundle.com" + href;
        IPage page = await context.NewPageAsync();

        await page.GotoAsync(bundleUrl, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.DOMContentLoaded
        });

        var uri = new Uri(page.Url);
        bundle.Url = uri.GetLeftPart(UriPartial.Path);

        //await page.Locator("p.marketing-blurb").WaitForAsync(new LocatorWaitForOptions
        //{
        //    Timeout = 10000
        //});

        //await RemoveCookiesBannerAsync(page);
        await AcceptCookiesAsync(page);

        var descriptionLocator = page.Locator("h1 + div.html-text:visible");

        bundle.Description = await descriptionLocator.CountAsync() > 0
            ? await descriptionLocator.InnerTextAsync()
            : string.Empty;

        ILocator noteLocator = page.Locator(
            "div.flex.flex-col.gap-2 > p.text-sm.font-normal.leading-5.text-amber-400:visible");

        bundle.Note = await noteLocator.CountAsync() > 0
            ? await noteLocator.InnerTextAsync()
            : string.Empty;

        string? imageUrl = "https://www.humblebundle.com" + await page
            .GetByTestId("bundle-logo")
            .Locator("img:visible")
            .GetAttributeAsync("src");

        bundle.ImageUrl = imageUrl ?? string.Empty;

        string countdown = (await page
            .GetByTestId("bundle-countdown")
            .Locator("p:visible")
            .InnerTextAsync())
            .Trim();



        //ILocator countdownLocator = page.GetByTestId("bundle-countdown");

        //ILocator hoursLocator = page.Locator(".js-hours").First;
        //var hours = await ParseTimeElement(bundle.Name, hoursLocator);

        //ILocator daysLocator = page.Locator(".js-days").First;
        //var days = await ParseTimeElement(bundle.Name, daysLocator);

        //ILocator minutesLocator = page.Locator(".js-minutes").First;
        //var minutes = await ParseTimeElement(bundle.Name, minutesLocator);

        DateTime expiryDate = DateTime.UtcNow.Add(ParseCountdown(countdown));

        bundle.ExpiryDate = expiryDate;

        ILocator tierFilters = page.Locator(
            "div[role='group'] > button[role='radio']:visible"); 
        
        int tierCount = Math.Max(1, await tierFilters.CountAsync());

        for (int tier = 0; tier < tierCount; tier++)
        {
            var bundleTier = new ScannedHumbleBundleTier
            {
                Tier = tierCount - tier
            };
            ILocator tierFilter = tierFilters.Nth(tier);

            if (await tierFilter.IsVisibleAsync())
                await tierFilter.ClickAsync();

            ILocator bundleItems = page.GetByTestId("bundle-item-card");

            //if (tier != 0)
            //{
            //    await page.WaitForFunctionAsync("() => !document.querySelector('.tier-item-view.flipping')");
            //}
            string price = (await tierFilter
                .Locator("span.text-base.leading-6")
                .InnerTextAsync()).Trim();            
            
            //string priceHeader = await page.Locator(".tier-header.js-tier-header").First.InnerTextAsync();

            //bundleTier.Price = ExtractPrice(price);

            int itemCount = await bundleItems.CountAsync();

            for (int item = 0; item < itemCount; item++)
            {
                string title = await bundleItems.Nth(item).Locator(@"div.line-clamp-2.font-extrabold.break-words.text-slate-50.text-xs.leading-4.lg\:text-sm.lg\:leading-5").InnerTextAsync();

                ILocator extraInfoLocator = bundleItems.Nth(item)
                    .Locator(".bg-informational.text-informational-foreground.rounded-full");

                string extraInfo = await extraInfoLocator.CountAsync() > 0
                    ? await extraInfoLocator.InnerTextAsync()
                    : string.Empty;

                var bundleItem = new ScannedHumbleBundleItem
                {
                    ItemName = title,
                    //ExtraInfo = await extraInfo.InnerTextAsync(),
                    ExtraInfo = extraInfo
                };

                bundleTier.HumbleBundleItems.Add(bundleItem);
            }
            bundle.BundleTiers.Add(bundleTier);
        }
        await page.CloseAsync();
        return bundle;
    }

    private async Task<int> ParseTimeElement(string bundleName, ILocator timeLocator)
    {
        int time = 0;
        try
        {
            if (await timeLocator.CountAsync() > 0)
            {
                _ = int.TryParse(
                    await timeLocator.First.InnerTextAsync(
                        new LocatorInnerTextOptions { Timeout = 2000 }),
                    out time);
            }
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Timeout while trying to get days for bundle {BundleName}", bundleName);
            time = 0;
        }

        return time;
    }

    private static decimal ExtractPrice(string priceHeader)
    {
        Match match = Regex.Match(priceHeader, @"£(\d+(?:\.\d{1,2})?)");

        return match.Success &&
               decimal.TryParse(match.Groups[1].Value, out decimal price)
            ? price
            : 0m;
    }

    private static TimeSpan ParseCountdown(string countdown)
    {
        Match match = Regex.Match(countdown,
            @"(?:Offer Ends in\s+)?(?:(\d+)d\s*:\s*)?(?:(\d+)h\s*:\s*)?(?:(\d+)m\s*:\s*)?(\d+)s$");

        if (!match.Success)
        {
            throw new FormatException($"Invalid countdown format: {countdown}");
        }

        int.TryParse(match.Groups[1].Value, out int days);
        int.TryParse(match.Groups[2].Value, out int hours);
        int.TryParse(match.Groups[3].Value, out int minutes);
        int.TryParse(match.Groups[4].Value, out int seconds);

        return new TimeSpan(days, hours, minutes, seconds);
    }

    private static async Task RemoveCookiesBannerAsync(IPage page)
    {
        await page.EvaluateAsync("""
() => {
    document.getElementById('onetrust-consent-sdk')?.remove();
}
""");
    }

    private static async Task AcceptCookiesAsync(IPage page)
    {
        ILocator acceptButton =
            page.Locator("#onetrust-accept-btn-handler");

        try
        {
            await acceptButton.WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Visible,
                Timeout = 5000
            });

            await acceptButton.ClickAsync();
        }
        catch (TimeoutException)
        {
            // OneTrust didn't appear.
        }
    }

    public async Task<ScannedHumbleBundle> GetBundleDetails(Domain.Entities.HumbleBundle bundle, CancellationToken ct)
    {
        using IPlaywright pw = await Playwright.CreateAsync();
        await using IBrowser browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions()
        {
            Headless = true
        });
        await using IBrowserContext context = await browser.NewContextAsync();

        var bundleScan = new ScannedHumbleBundle
        {
            Name = bundle.Name,
            BundleType = bundle.BundleType,
        };

        var s = new Uri(bundle.Url);

        ScannedHumbleBundle humbleBundle = await ParseBundle(context, s.LocalPath, bundleScan);

        return humbleBundle;
    }
}
