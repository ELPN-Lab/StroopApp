using StroopApp.ViewModels.Experiment.Participant.Common;
using Xunit;

namespace StroopApp.XUnitTests.ViewModels.ParticipantResponse
{
	/// <summary>
	/// Invariants of <see cref="ResponseWindow{TAnswer}"/> that complete <see cref="ResponseWindowTests"/>:
	/// the recorded reaction time never exceeds the deadline, the default clock is the system one,
	/// and the Task.WhenAny pattern used by the view models cannot accept a late answer.
	/// </summary>
	public class ResponseWindowInvariantTests
	{
		private readonly ManualTimeProvider _clock = new();

		[Theory]
		[InlineData(250)]
		[InlineData(498)]
		[InlineData(546)]
		[InlineData(5000)]
		public void RecordedReactionTime_NeverExceedsDeadline_ForAnyDelay(double deadlineMs)
		{
			// Sweeps delays from well before to well after the deadline, with a fractional step.
			for (double delayMs = 0; delayMs <= deadlineMs + 30; delayMs += 0.25)
			{
				var clock = new ManualTimeProvider();
				var window = new ResponseWindow<string>(clock);
				window.Open(deadlineMs);
				clock.AdvanceMilliseconds(delayMs);

				bool accepted = window.TryRespond("red");
				var result = window.Close();

				Assert.Equal(accepted, result.IsAnswered);
				Assert.Equal(delayMs <= deadlineMs, accepted);
				if (result.IsAnswered)
					Assert.True(result.ReactionTimeMs <= deadlineMs, $"Reaction time {result.ReactionTimeMs} ms exceeds deadline {deadlineMs} ms (delay {delayMs} ms).");
			}
		}

		[Fact]
		public void Close_OnTimeout_ReturnsNoAnswerAndNaNReactionTime()
		{
			var window = new ResponseWindow<string>(_clock);
			window.Open(500);
			_clock.AdvanceMilliseconds(600);

			var result = window.Close();

			Assert.False(result.IsAnswered);
			Assert.Null(result.Answer);
			Assert.True(double.IsNaN(result.ReactionTimeMs));
		}

		[Fact]
		public void Open_AfterAcceptedAnswer_ClearsPreviousResultAndSignal()
		{
			var window = new ResponseWindow<string>(_clock);
			window.Open(500);
			_clock.AdvanceMilliseconds(100);
			window.TryRespond("red");
			Assert.True(window.ResponseTask.IsCompleted);

			window.Open(500);

			Assert.True(window.IsOpen);
			Assert.False(window.ResponseTask.IsCompleted);
			Assert.False(window.Close().IsAnswered);
		}

		[Fact]
		public async Task WhenAnyPattern_LateKeyBeforeDelayedTimeoutContinuation_IsTreatedAsTimeout()
		{
			// Reproduces the issue: the key event is processed after the deadline
			// but before the timeout continuation of Task.WhenAny runs.
			var window = new ResponseWindow<string>(_clock);
			window.Open(546);
			var delayTask = Task.CompletedTask; // the delay has already elapsed, its continuation has not run yet

			_clock.AdvanceMilliseconds(553.7644);
			window.TryRespond("red");

			await Task.WhenAny(window.ResponseTask, delayTask);
			var result = window.Close();

			Assert.False(result.IsAnswered);
			Assert.True(double.IsNaN(result.ReactionTimeMs));
		}

		[Fact]
		public async Task WhenAnyPattern_OnTimeKey_CompletesBeforeDelayAndKeepsReactionTime()
		{
			var window = new ResponseWindow<string>(_clock);
			window.Open(546);
			var neverEndingDelay = new TaskCompletionSource().Task;

			_clock.AdvanceMilliseconds(300);
			window.TryRespond("red");

			var completed = await Task.WhenAny(window.ResponseTask, neverEndingDelay);
			var result = window.Close();

			Assert.Same(window.ResponseTask, completed);
			Assert.True(result.IsAnswered);
			Assert.Equal(300, result.ReactionTimeMs, 6);
		}

		[Fact]
		public async Task TryRespond_ConcurrentAnswers_AcceptsExactlyOne()
		{
			var window = new ResponseWindow<int>(_clock);
			window.Open(1000);
			_clock.AdvanceMilliseconds(100);

			var attempts = Enumerable.Range(1, 32)
				.Select(i => Task.Run(() => window.TryRespond(i)))
				.ToArray();
			bool[] outcomes = await Task.WhenAll(attempts);

			Assert.Equal(1, outcomes.Count(accepted => accepted));
			var result = window.Close();
			Assert.True(result.IsAnswered);
			Assert.Equal(100, result.ReactionTimeMs, 6);
		}

		[Fact]
		public async Task DefaultClock_MeasuresRealElapsedTimeAndEnforcesDeadline()
		{
			// AC-4: with no injected clock the window reads the system high-resolution counter.
			var window = new ResponseWindow<string>();
			window.Open(100000);
			await Task.Delay(50);

			Assert.True(window.TryRespond("red"));
			var result = window.Close();

			Assert.True(result.IsAnswered);
			Assert.InRange(result.ReactionTimeMs, 40, 5000);

			window.Open(20);
			await Task.Delay(100);

			Assert.False(window.TryRespond("red"));
			Assert.False(window.Close().IsAnswered);
		}
	}
}
