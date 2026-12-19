using WinPEBuilder.Launcher.Model;

namespace WinPEBuilder.Tests;

/// <summary>Troca de resolução com rede de segurança: lista, teste prévio, restauração e reversão.</summary>
public sealed class DisplayModesTests
{
    private sealed class FakeDisplay : IDisplayApi
    {
        public DisplayMode Now { get; set; } = new() { Width = 1024, Height = 768, BitsPerPixel = 32, Frequency = 60 };

        public List<DisplayMode> Modes { get; } = [];

        public HashSet<(int W, int H)> RejectedInTest { get; } = [];

        public HashSet<(int W, int H)> FailOnApply { get; } = [];

        public List<string> Calls { get; } = [];

        public DisplayMode GetCurrent() => Now;

        public IList<DisplayMode> GetModes() => Modes;

        public int Test(DisplayMode mode)
        {
            Calls.Add($"test {mode.Width}x{mode.Height}");
            return RejectedInTest.Contains((mode.Width, mode.Height)) ? -2 : 0;
        }

        public int Apply(DisplayMode mode)
        {
            Calls.Add($"apply {mode.Width}x{mode.Height}");
            if (FailOnApply.Contains((mode.Width, mode.Height)))
            {
                return -1;
            }

            Now = mode;
            return 0;
        }
    }

    private static DisplayMode M(int w, int h, int bpp = 32, int hz = 60) => new() { Width = w, Height = h, BitsPerPixel = bpp, Frequency = hz };

    private static FakeDisplay Fake(params DisplayMode[] modes)
    {
        var fake = new FakeDisplay();
        fake.Modes.AddRange(modes);
        return fake;
    }

    [Fact]
    public void Available_ListsDistinctSizesLargestFirst_PreferringMoreColorsAnd60Hz()
    {
        var fake = Fake(
            M(800, 600), M(1920, 1080, 32, 75), M(1920, 1080, 32, 60), M(1920, 1080, 16, 60), M(1366, 768, 32, 144), M(1366, 768, 32, 30),
            M(640, 480, 8, 60), M(1024, 768));

        var list = new ResolutionChanger(fake).Available();

        Assert.Equal(["1920 x 1080", "1366 x 768", "1024 x 768", "800 x 600"], list.Select(m => m.ToString()));
        Assert.Equal(60, list[0].Frequency);
        Assert.Equal(32, list[0].BitsPerPixel);
        Assert.Equal(144, list[1].Frequency); // sem 60 Hz: a maior taxa
        Assert.Equal("1920 x 1080", new ResolutionChanger(fake).Largest()!.ToString());
    }

    [Fact]
    public void Available_HidesModesTheDriverRefusesInTest_BasicDriversListMoreThanTheyAccept()
    {
        var fake = Fake(M(1920, 1080), M(1280, 720), M(1024, 768), M(800, 600));
        fake.RejectedInTest.Add((1920, 1080));
        fake.RejectedInTest.Add((800, 600));

        var changer = new ResolutionChanger(fake);

        Assert.Equal(["1280 x 720", "1024 x 768"], changer.Available().Select(m => m.ToString()));
        Assert.Equal("1280 x 720", changer.Largest()!.ToString());
        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("apply")); // listar nunca aplica nada
    }

    [Fact]
    public void Available_EmptyOrOnlyOldColorDepths_IsEmpty_AndLargestIsNull()
    {
        var changer = new ResolutionChanger(Fake(M(640, 480, 8)));

        Assert.Empty(changer.Available());
        Assert.Null(changer.Largest());
    }

    [Fact]
    public void TryChange_Compatible_AppliesAndKeepsPreviousForRevert()
    {
        var fake = Fake(M(1024, 768), M(1920, 1080));
        var changer = new ResolutionChanger(fake);

        var result = changer.TryChange(M(1920, 1080));

        Assert.Equal(ChangeOutcome.Applied, result.Outcome);
        Assert.Equal("1024 x 768", result.Previous.ToString());
        Assert.Equal("1920 x 1080", fake.Now.ToString());
        Assert.Equal(["test 1920x1080", "apply 1920x1080"], fake.Calls);

        Assert.True(changer.Revert(result.Previous));
        Assert.Equal("1024 x 768", fake.Now.ToString());
    }

    [Fact]
    public void TryChange_RejectedByDriverTest_ChangesNothing()
    {
        var fake = Fake(M(1024, 768), M(2560, 1440));
        fake.RejectedInTest.Add((2560, 1440));

        var result = new ResolutionChanger(fake).TryChange(M(2560, 1440));

        Assert.Equal(ChangeOutcome.Rejected, result.Outcome);
        Assert.Equal("1024 x 768", fake.Now.ToString());
        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("apply"));
    }

    [Fact]
    public void TryChange_ApplyFails_RestoresThePreviousResolutionAutomatically()
    {
        var fake = Fake(M(1024, 768), M(1920, 1080));
        fake.FailOnApply.Add((1920, 1080));

        var result = new ResolutionChanger(fake).TryChange(M(1920, 1080));

        Assert.Equal(ChangeOutcome.FailedRestored, result.Outcome);
        Assert.Equal("1024 x 768", fake.Now.ToString());
        Assert.Equal(["test 1920x1080", "apply 1920x1080", "apply 1024x768"], fake.Calls);
    }

    [Fact]
    public void TryChange_ApplyAndRestoreBothFail_ReportsIt()
    {
        var fake = Fake(M(1024, 768), M(1920, 1080));
        fake.FailOnApply.Add((1920, 1080));
        fake.FailOnApply.Add((1024, 768));

        var result = new ResolutionChanger(fake).TryChange(M(1920, 1080));

        Assert.Equal(ChangeOutcome.FailedNotRestored, result.Outcome);
    }

    [Fact]
    public void TryChange_SameSize_DoesNothing()
    {
        var fake = Fake(M(1024, 768));

        var result = new ResolutionChanger(fake).TryChange(M(1024, 768, 32, 75));

        Assert.Equal(ChangeOutcome.Unchanged, result.Outcome);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void Revert_WithoutPrevious_IsFalse_AndNullApiIsRefused()
    {
        Assert.False(new ResolutionChanger(Fake()).Revert(null));
        Assert.Throws<ArgumentNullException>(() => new ResolutionChanger(null));
        Assert.Throws<ArgumentNullException>(() => new ResolutionChanger(Fake()).TryChange(null));
    }

    // ---- confirmar ou reverter (sem resposta = voltar) ----

    private static (FakeDisplay Fake, ResolutionChanger Changer, ChangeResult Applied) AppliedChange()
    {
        var fake = Fake(M(1920, 1080), M(1024, 768));
        var changer = new ResolutionChanger(fake);
        var applied = changer.TryChange(M(1920, 1080));
        Assert.Equal(ChangeOutcome.Applied, applied.Outcome);
        fake.Calls.Clear();
        return (fake, changer, applied);
    }

    [Fact]
    public void ConfirmOrRevert_UserKeeps_StaysOnTheNewResolution()
    {
        var (fake, changer, applied) = AppliedChange();

        Assert.Equal(ConfirmOutcome.Kept, changer.ConfirmOrRevert(applied, () => true));
        Assert.Equal((1920, 1080), (fake.Now.Width, fake.Now.Height));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void ConfirmOrRevert_NoConfirmation_GoesBackToThePrevious()
    {
        var (fake, changer, applied) = AppliedChange();

        Assert.Equal(ConfirmOutcome.Reverted, changer.ConfirmOrRevert(applied, () => false));
        Assert.Equal(["apply 1024x768"], fake.Calls);
        Assert.Equal((1024, 768), (fake.Now.Width, fake.Now.Height));
    }

    [Fact]
    public void ConfirmOrRevert_AskingFails_IsTreatedAsNoConfirmation()
    {
        var (fake, changer, applied) = AppliedChange();

        Assert.Equal(ConfirmOutcome.Reverted, changer.ConfirmOrRevert(applied, () => throw new InvalidOperationException("janela não abriu")));
        Assert.Equal((1024, 768), (fake.Now.Width, fake.Now.Height));
    }

    [Fact]
    public void ConfirmOrRevert_RevertFails_IsReported_AndOnlyAppliedChangesCanBeConfirmed()
    {
        var (fake, changer, applied) = AppliedChange();
        fake.FailOnApply.Add((1024, 768));

        Assert.Equal(ConfirmOutcome.RevertFailed, changer.ConfirmOrRevert(applied, () => false));
        Assert.Throws<ArgumentException>(() => changer.ConfirmOrRevert(new ChangeResult { Outcome = ChangeOutcome.Rejected }, () => true));
        Assert.Throws<ArgumentNullException>(() => changer.ConfirmOrRevert(applied, null));
    }

    [Fact]
    public void Countdown_ExpiresExactlyAfterItsSeconds_AndShowsTheTimeLeft()
    {
        var countdown = new ConfirmCountdown(3);
        Assert.Contains("3 s", countdown.Text);

        Assert.False(countdown.Tick());
        Assert.False(countdown.Tick());
        Assert.Contains("1 s", countdown.Text);
        Assert.True(countdown.Tick());   // 3º segundo: expirou = reverter
        Assert.True(countdown.Tick());   // continua expirado
        Assert.Equal(0, countdown.SecondsLeft);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConfirmCountdown(0));
    }
}
