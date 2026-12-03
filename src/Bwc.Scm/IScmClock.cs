namespace Bwc.Scm;

public interface IScmClock
{
    long GetTimestamp();

    TimeSpan GetElapsedTime(long startingTimestamp);

    void Delay(TimeSpan duration, CancellationToken cancellationToken);
}
