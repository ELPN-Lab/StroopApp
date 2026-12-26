using StroopApp.ViewModels.Experiment.Participant.Common;
using Xunit;

namespace StroopApp.XUnitTests.ViewModels.ParticipantResponse
{
	/// <summary>
	/// Hand-written clock: the test moves time explicitly, so the deadline can be checked deterministically.
	/// Timestamps are expressed in TimeSpan ticks (100 ns), which makes fractional milliseconds exact.
	/// </summary>
	internal sealed class ManualTimeProvider : TimeProvider
	{
		private long _timestamp;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;

		public override long GetTimestamp() => _timestamp;

		public void Advance(TimeSpan delta) => _timestamp += delta.Ticks;

		public void AdvanceMilliseconds(double milliseconds) => _timestamp += (long)Math.Round(milliseconds * TimeSpan.TicksPerMillisecond);
	}

	public class ResponseWindowTests
	{
		private readonly ManualTimeProvider _clock = new();

		private ResponseWindow<string> OpenWindow(double deadlineMs)
		{
			var window = new ResponseWindow<string>(_clock);
			window.Open(deadlineMs);
			return window;
		}

		[Fact]
		public void TryRespond_JustBeforeDeadline_IsAcceptedWithExactElapsedTime()
		{
			var window = OpenWindow(546);
			_clock.AdvanceMilliseconds(545.9);

			Assert.True(window.TryRespond("red"));

			var result = window.Close();
			Assert.True(result.IsAnswered);
			Assert.Equal("red", result.Answer);
			Assert.Equal(545.9, result.ReactionTimeMs, 6);
		}

		[Fact]
		public void TryRespond_ExactlyAtDeadline_IsAccepted()
		{
			var window = OpenWindow(498);
			_clock.AdvanceMilliseconds(498);

			Assert.True(window.TryRespond("blue"));

			var result = window.Close();
			Assert.True(result.IsAnswered);
			Assert.Equal(498, result.ReactionTimeMs, 6);
		}

		[Fact]
		public void TryRespond_JustAfterDeadline_IsRejected()
		{
			var window = OpenWindow(546);
			_clock.AdvanceMilliseconds(546.0001);

			Assert.False(window.TryRespond("red"));
			Assert.False(window.ResponseTask.IsCompleted);

			var result = window.Close();
			Assert.False(result.IsAnswered);
			Assert.Null(result.Answer);
		}

		[Theory]
		[InlineData(546, 553.7644)]
		[InlineData(498, 505.9839)]
		public void TryRespond_ReportedCasesOfTheIssue_AreRejectedAndCloseReturnsTimeout(double deadlineMs, double lateResponseMs)
		{
			var window = OpenWindow(deadlineMs);
			_clock.AdvanceMilliseconds(lateResponseMs);

			Assert.False(window.TryRespond("green"));

			var result = window.Close();
			Assert.False(result.IsAnswered);
			Assert.Equal(ResponseResult<string>.Timeout, result);
		}

		[Fact]
		public void Close_WhenTimeoutContinuationRunsLate_StillReportsTimeout()
		{
			var window = OpenWindow(546);
			_clock.AdvanceMilliseconds(300);
			Assert.False(window.ResponseTask.IsCompleted);

			// The delay fired at 546 ms but its continuation only runs 15 ms later;
			// a key pressed in between must not be accepted.
			_clock.AdvanceMilliseconds(246 + 7.7644);
			bool accepted = window.TryRespond("red");
			_clock.AdvanceMilliseconds(7);
			var result = window.Close();

			Assert.False(accepted);
			Assert.False(result.IsAnswered);
		}

		[Fact]
		public void TryRespond_SecondAnswer_IsIgnoredAndFirstOneIsKept()
		{
			var window = OpenWindow(1000);
			_clock.AdvanceMilliseconds(200);
			Assert.True(window.TryRespond("red"));

			_clock.AdvanceMilliseconds(100);
			Assert.False(window.TryRespond("blue"));

			var result = window.Close();
			Assert.Equal("red", result.Answer);
			Assert.Equal(200, result.ReactionTimeMs, 6);
		}

		[Fact]
		public void TryRespond_AcceptedAnswer_CompletesResponseTask()
		{
			var window = OpenWindow(1000);
			Assert.False(window.ResponseTask.IsCompleted);

			window.TryRespond("red");

			Assert.True(window.ResponseTask.IsCompleted);
		}

		[Fact]
		public void TryRespond_AfterClose_IsIgnored()
		{
			var window = OpenWindow(1000);
			_clock.AdvanceMilliseconds(100);
			window.Close();

			Assert.False(window.TryRespond("red"));
			Assert.False(window.Close().IsAnswered);
		}

		[Fact]
		public void TryRespond_BeforeOpen_IsIgnored()
		{
			var window = new ResponseWindow<string>(_clock);

			Assert.False(window.TryRespond("red"));
			Assert.False(window.IsOpen);
			Assert.False(window.Close().IsAnswered);
		}

		[Fact]
		public void ResponseTask_BeforeOpen_Throws()
		{
			var window = new ResponseWindow<string>(_clock);

			Assert.Throws<InvalidOperationException>(() => { _ = window.ResponseTask; });
		}

		[Fact]
		public void Close_CalledTwiceAfterAnswer_ReturnsSameOutcome()
		{
			var window = OpenWindow(1000);
			_clock.AdvanceMilliseconds(250);
			window.TryRespond("red");

			var first = window.Close();
			var second = window.Close();

			Assert.Equal(first, second);
			Assert.True(second.IsAnswered);
		}

		[Fact]
		public void Open_AgainAfterClose_StartsFreshWindowFromNewOrigin()
		{
			var window = OpenWindow(500);
			_clock.AdvanceMilliseconds(400);
			window.TryRespond("red");
			window.Close();

			_clock.AdvanceMilliseconds(5000);
			window.Open(500);
			_clock.AdvanceMilliseconds(120);

			Assert.True(window.TryRespond("blue"));
			var result = window.Close();
			Assert.Equal("blue", result.Answer);
			Assert.Equal(120, result.ReactionTimeMs, 6);
		}

		[Fact]
		public void TryRespond_WithEnumAnswer_RecordsGoAnswerAndRejectsLateOne()
		{
			var window = new ResponseWindow<TestAnswer>(_clock);
			window.Open(400);
			_clock.AdvanceMilliseconds(401);

			Assert.False(window.TryRespond(TestAnswer.Go));
			Assert.False(window.Close().IsAnswered);

			window.Open(400);
			_clock.AdvanceMilliseconds(399);
			Assert.True(window.TryRespond(TestAnswer.Go));
			Assert.Equal(TestAnswer.Go, window.Close().Answer);
		}

		private enum TestAnswer
		{
			None,
			Go
		}
	}
}
