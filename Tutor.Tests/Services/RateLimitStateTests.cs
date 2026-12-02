using Tutor.Core.Services.Queue;

namespace Tutor.Tests.Services;

public class RateLimitStateTests
{
    [Test]
    public void CanMakeApiCall_NotRateLimited_ReturnsTrue()
    {
        var state = new RateLimitState();

        Assert.That(state.CanMakeApiCall(), Is.True);
    }

    [Test]
    public void CanMakeApiCall_RateLimitedWithNoRetryAfter_ReturnsTrue()
    {
        var state = new RateLimitState { IsRateLimited = true, RetryAfter = null };

        Assert.That(state.CanMakeApiCall(), Is.True);
    }

    [Test]
    public void CanMakeApiCall_RateLimitedBeforeRetryAfter_ReturnsFalse()
    {
        var state = new RateLimitState
        {
            IsRateLimited = true,
            RetryAfter = DateTime.UtcNow.AddMinutes(1)
        };

        Assert.That(state.CanMakeApiCall(), Is.False);
    }

    [Test]
    public void CanMakeApiCall_RateLimitedAfterRetryAfter_ReturnsTrue()
    {
        var state = new RateLimitState
        {
            IsRateLimited = true,
            RetryAfter = DateTime.UtcNow.AddMinutes(-1)
        };

        Assert.That(state.CanMakeApiCall(), Is.True);
    }

    [Test]
    public void RecordRateLimitError_SetsRateLimitedAndIncrementsConsecutiveErrors()
    {
        var state = new RateLimitState();

        state.RecordRateLimitError();

        Assert.That(state.IsRateLimited, Is.True);
        Assert.That(state.ConsecutiveRateLimitErrors, Is.EqualTo(1));
        Assert.That(state.RateLimitedAt, Is.Not.Null);
        Assert.That(state.RetryAfter, Is.Not.Null);
    }

    [Test]
    public void RecordRateLimitError_WithExplicitRetryAfterSeconds_UsesProvidedValue()
    {
        var state = new RateLimitState();
        var before = DateTime.UtcNow;

        state.RecordRateLimitError(retryAfterSeconds: 30);

        Assert.That(state.RetryAfter, Is.GreaterThanOrEqualTo(before.AddSeconds(30)));
        Assert.That(state.RetryAfter, Is.LessThan(before.AddSeconds(31)));
    }

    [Test]
    public void RecordRateLimitError_WithoutRetryAfterSeconds_BacksOffExponentially()
    {
        var state = new RateLimitState();
        var before = DateTime.UtcNow;

        state.RecordRateLimitError(); // 1st: 60 * 2^0 = 60s
        var firstRetryAfter = state.RetryAfter!.Value;

        state.RecordRateLimitError(); // 2nd: 60 * 2^1 = 120s
        var secondRetryAfter = state.RetryAfter!.Value;

        state.RecordRateLimitError(); // 3rd: 60 * 2^2 = 240s
        var thirdRetryAfter = state.RetryAfter!.Value;

        Assert.That(state.ConsecutiveRateLimitErrors, Is.EqualTo(3));
        Assert.That(firstRetryAfter, Is.GreaterThanOrEqualTo(before.AddSeconds(60)));
        Assert.That(firstRetryAfter, Is.LessThan(before.AddSeconds(61)));
        Assert.That(secondRetryAfter, Is.GreaterThanOrEqualTo(before.AddSeconds(120)));
        Assert.That(secondRetryAfter, Is.LessThan(before.AddSeconds(121)));
        Assert.That(thirdRetryAfter, Is.GreaterThanOrEqualTo(before.AddSeconds(240)));
        Assert.That(thirdRetryAfter, Is.LessThan(before.AddSeconds(241)));
    }

    [Test]
    public void RecordRateLimitError_BackoffIsCappedAtFiveMinutes()
    {
        var state = new RateLimitState();

        for (var i = 0; i < 9; i++)
        {
            state.RecordRateLimitError();
        }

        var beforeLast = DateTime.UtcNow;
        state.RecordRateLimitError();

        Assert.That(state.RetryAfter, Is.GreaterThanOrEqualTo(beforeLast.AddSeconds(300)));
        Assert.That(state.RetryAfter, Is.LessThan(beforeLast.AddSeconds(301)));
    }

    [Test]
    public void RecordSuccess_ResetsRateLimitState()
    {
        var state = new RateLimitState();
        state.RecordRateLimitError();

        state.RecordSuccess();

        Assert.That(state.IsRateLimited, Is.False);
        Assert.That(state.ConsecutiveRateLimitErrors, Is.EqualTo(0));
        Assert.That(state.RetryAfter, Is.Null);
    }
}
