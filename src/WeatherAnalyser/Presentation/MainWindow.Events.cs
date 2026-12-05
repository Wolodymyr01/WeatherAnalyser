using System.Windows.Controls;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private void EventFailed(string operation, Exception exception, TextBlock status)
    {
        if (exception is OperationCanceledException && lifetime.IsCancellationRequested) return;
        logger.RecordFailure(operation, exception);
        if (!lifetime.IsCancellationRequested) status.Text = "The operation failed. Try again.";
    }
}
