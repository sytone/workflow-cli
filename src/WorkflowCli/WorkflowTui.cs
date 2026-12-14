using Newtonsoft.Json.Linq;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace WorkflowCli;

/// <summary>Coordinates local workflow inspection and child-process execution in an interactive terminal.</summary>
public static class WorkflowTui
{
    /// <summary>Runs the TUI with the caller's timeout and process policy, keeping execution output out of the terminal UI.</summary>
    public static int Run(int timeout, bool allowProcess)
    {
        using IApplication app = Application.Create();
        app.Init();
        using Window window = new() { Title = "Workflow CLI | Esc: quit | Tab: navigate" };
        var flowPath = new TextField { X = 10, Y = 0, Width = Dim.Fill(14) };
        var flowBrowse = new Button { X = Pos.AnchorEnd(13), Y = 0, Text = "_Browse" };
        var dataPath = new TextField { X = 10, Y = 2, Width = Dim.Fill(14) };
        var dataBrowse = new Button { X = Pos.AnchorEnd(13), Y = 2, Text = "B_rowse" };
        var load = new Button { X = 0, Y = 4, Text = "_Load" };
        var run = new Button { X = Pos.Right(load) + 1, Y = 4, Text = "_Run" };
        var cancel = new Button { X = Pos.Right(run) + 1, Y = 4, Text = "_Cancel", Enabled = false };
        var quit = new Button { X = Pos.Right(cancel) + 1, Y = 4, Text = "_Quit" };
        var status = new Label
        {
            X = 0, Y = 6, Width = Dim.Fill(),
            Text = allowProcess ? "Trusted workflows only. Process execution ENABLED." : "Trusted workflows only. Process execution disabled."
        };
        var preview = new TextView
        {
            X = 0, Y = 8, Width = Dim.Fill(), Height = Dim.Percent(45),
            ReadOnly = true, Text = "Load a workflow JSON file to inspect its steps."
        };
        var resultLabel = new Label { X = 0, Y = Pos.Bottom(preview), Text = "Run result and logs:" };
        var output = new TextView
        {
            X = 0, Y = Pos.Bottom(resultLabel), Width = Dim.Fill(), Height = Dim.Fill(),
            ReadOnly = true, Text = "No workflow run yet."
        };
        window.Add(new Label { X = 0, Y = 0, Text = "Workflow:" }, flowPath, flowBrowse,
            new Label { X = 0, Y = 2, Text = "Data:" }, dataPath, dataBrowse,
            load, run, cancel, quit, status, preview, resultLabel, output);

        string? loadedFlow = null;
        string? loadedData = null;
        string? loadedFlowContent = null;
        string? loadedDataContent = null;
        CancellationTokenSource? runCancellation = null;
        Task<WorkflowCommandResult>? running = null;

        // Keep file selection inside the application loop so the terminal view remains consistent.
        string? PickFile(string title)
        {
            using var dialog = new OpenDialog { Title = title, OpenMode = OpenMode.File, MustExist = true, Path = Environment.CurrentDirectory };
            app.Run(dialog);
            return dialog.FilePaths.FirstOrDefault();
        }

        // Capture reviewed file contents so a later run can detect changes since inspection.
        bool LoadFiles()
        {
            try
            {
                var workflowFile = Path.GetFullPath(flowPath.Text);
                var workflow = File.ReadAllText(workflowFile);
                var description = WorkflowPreview.Describe(workflow);
                var dataFile = string.IsNullOrWhiteSpace(dataPath.Text) ? null : Path.GetFullPath(dataPath.Text);
                string? dataContent = null;
                if (dataFile is not null)
                {
                    dataContent = File.ReadAllText(dataFile);
                    var data = JToken.Parse(dataContent);
                    if (data is not JObject)
                        throw new ArgumentException("Data file must contain a JSON object.");
                }
                loadedFlow = workflowFile;
                loadedData = dataFile;
                loadedFlowContent = workflow;
                loadedDataContent = dataContent;
                preview.Text = description;
                status.Text = "Loaded for inspection. Run validates and reads the files again.";
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                loadedFlow = null;
                loadedData = null;
                loadedFlowContent = null;
                loadedDataContent = null;
                preview.Text = "No workflow loaded.";
                status.Text = $"Load failed: {ex.Message}";
                return false;
            }
        }

        flowBrowse.Accepting += (_, e) =>
        {
            var path = PickFile("Select workflow JSON");
            if (path is not null) flowPath.Text = path;
            e.Handled = true;
        };
        dataBrowse.Accepting += (_, e) =>
        {
            var path = PickFile("Select data JSON");
            if (path is not null) dataPath.Text = path;
            e.Handled = true;
        };
        load.Accepting += (_, e) => { LoadFiles(); e.Handled = true; };
        run.Accepting += (_, e) =>
        {
            e.Handled = true;
            if (running is not null) return;
            if (loadedFlow is null)
            {
                status.Text = "Load and review a workflow before running it.";
                return;
            }
            try
            {
                var currentFlow = Path.GetFullPath(flowPath.Text);
                var currentData = string.IsNullOrWhiteSpace(dataPath.Text) ? null : Path.GetFullPath(dataPath.Text);
                if (!string.Equals(loadedFlow, currentFlow, StringComparison.Ordinal) ||
                    !string.Equals(loadedData, currentData, StringComparison.Ordinal) ||
                    loadedFlowContent != File.ReadAllText(currentFlow) ||
                    (currentData is not null && loadedDataContent != File.ReadAllText(currentData)))
                {
                    if (LoadFiles())
                        status.Text = "Files changed. Review the refreshed preview and select Run again.";
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                status.Text = $"Cannot read files: {ex.Message}";
                return;
            }
            var args = new List<string> { "run", loadedFlow!, "--timeout", timeout.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (loadedData is not null) { args.Add("--data"); args.Add(loadedData); }
            if (allowProcess) args.Add("--allow-process");
            runCancellation = new CancellationTokenSource();
            running = WorkflowCommand.RunAsync(args, runCancellation.Token);
            output.Text = "Running... output will appear when the workflow finishes.";
            status.Text = "Running workflow...";
            run.Enabled = load.Enabled = flowPath.Enabled = dataPath.Enabled = flowBrowse.Enabled = dataBrowse.Enabled = false;
            cancel.Enabled = true;
        };
        cancel.Accepting += (_, e) =>
        {
            runCancellation?.Cancel();
            status.Text = "Cancelling workflow...";
            e.Handled = true;
        };
        quit.Accepting += (_, e) => { app.RequestStop(); e.Handled = true; };

        app.AddTimeout(TimeSpan.FromMilliseconds(100), () =>
        {
            if (running is not { IsCompleted: true }) return true;
            try
            {
                var result = running.GetAwaiter().GetResult();
                output.Text = $"Exit code: {result.ExitCode}\n\n{result.Error}\n{result.Output}";
                status.Text = result.ExitCode == 0 ? "Workflow completed." : "Workflow failed; see output below.";
            }
            catch (OperationCanceledException)
            {
                output.Text = "Workflow cancelled.";
                status.Text = "Workflow cancelled.";
            }
            catch (Exception ex)
            {
                output.Text = ex.Message;
                status.Text = "Could not run workflow.";
            }
            running = null;
            runCancellation?.Dispose();
            runCancellation = null;
            run.Enabled = load.Enabled = flowPath.Enabled = dataPath.Enabled = flowBrowse.Enabled = dataBrowse.Enabled = true;
            cancel.Enabled = false;
            return true;
        });

        try
        {
            app.Run(window);
        }
        finally
        {
            if (running is not null)
            {
                runCancellation?.Cancel();
                try { running.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                finally { runCancellation?.Dispose(); }
            }
        }
        return 0;
    }
}
