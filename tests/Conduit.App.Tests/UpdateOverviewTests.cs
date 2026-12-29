using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.Core.Sharing;

namespace Conduit.App.Tests;

public class UpdateOverviewTests
{
    [Fact]
    public void Risky_update_needs_the_check_mark()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var vm = new UpdateOverviewViewModel(TestDocs.RiskyUpdate(), "acme.cdx");
            Assert.Equal(2, vm.ReviewCount);   // changed address, and a new host that inherits the password
            Assert.False(vm.CanApply);

            var row = vm.Changes.Single(c => c.Name == "srv01");
            Assert.Equal("Uses your saved credential: ADM Acme (ACME\\adm)", row.WarningText);
            Assert.Equal(new UpdateFieldRow("Address", "srv01.acme.example:3389", "203.0.113.9:3389"), Assert.Single(row.Fields));

            vm.IsReviewed = true;
            Assert.True(vm.CanApply);
        });
    }

    [Fact]
    public void Harmless_update_can_be_applied_at_once()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var vm = new UpdateOverviewViewModel(new UpdatePreview(new MergeResult(0, 0, 0, 0), []), "acme.cdx");
            Assert.True(vm.CanApply);
            Assert.False(vm.HasChanges);
        });
    }

    [Fact]
    public void Hidden_characters_are_removed_from_untrusted_text()
    {
        Assert.Equal("srv01.example", DisplayText.Clean("srv\u202E01\u200B.example\u001b"));
        Assert.Equal("a b", DisplayText.Clean("a\r\nb"));
        Assert.Equal("a\nb", DisplayText.Clean("a\r\nb", keepLines: true));
        Assert.Equal("aaaaa…", DisplayText.Clean(new string('a', 50), maxLength: 5));
    }
}
