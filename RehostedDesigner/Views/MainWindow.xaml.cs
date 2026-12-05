using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Activities;
using System.IO;
using System.Activities.XamlIntegration;
using Microsoft.Win32;
using RehostedWorkflowDesigner.Helpers;
using System.ComponentModel;
using System.Activities.Presentation;
using System.Activities.Presentation.Services;
using System.Activities.Presentation.View;
using System.Windows.Threading;

namespace RehostedWorkflowDesigner.Views
{

    public partial class MainWindow : INotifyPropertyChanged
    {
        private WorkflowApplication _wfApp;
        private CustomTrackingParticipant _executionLog;
        private WorkflowOutputWriter _workflowOutput;
        private bool _hasWorkflowOutput;

        private string _currentWorkflowFile = string.Empty;
        private readonly DispatcherTimer _timer;
        private WorkflowDesigner _designer;
        private ModelService _modelService;
        private bool _hasUnsavedChanges;
        private bool _stopRequested;


        public MainWindow()
        {
            InitializeComponent();
            var workArea = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, workArea.Width);
            MinHeight = Math.Min(MinHeight, workArea.Height);
            Width = Math.Min(Width, workArea.Width);
            Height = Math.Min(Height, workArea.Height);
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (sender, args) =>
            {
                NotifyPropertyChanged(nameof(ExecutionLog));
                FlushWorkflowOutput();
            };

            InitializeActivitiesToolbox();

            AttachDesigner();
        }

        public string ExecutionLog => _executionLog?.TrackData ?? string.Empty;

        private void AttachDesigner()
        {
            if (_modelService != null)
                _modelService.ModelChanged -= OnModelChanged;
            _designer?.Context.Items.Unsubscribe<Selection>(OnSelectionChanged);
            _designer = CustomWfDesigner.Instance;
            WfDesignerBorder.Child = _designer.View;
            WfPropertyBorder.Child = _designer.PropertyInspectorView;
            _modelService = _designer.Context.Services.GetService<ModelService>();
            _modelService.ModelChanged += OnModelChanged;
            _designer.Context.Items.Subscribe<Selection>(OnSelectionChanged);
            OnSelectionChanged(_designer.Context.Items.GetValue<Selection>());
            _hasUnsavedChanges = false;
            UpdateWorkflowTitle();
        }

        private void OnModelChanged(object sender, ModelChangedEventArgs e)
        {
            _hasUnsavedChanges = true;
            UpdateWorkflowTitle();
        }

        private void OnSelectionChanged(Selection selection)
        {
            var item = selection?.PrimarySelection;
            var activity = item?.GetCurrentValue() as Activity;
            PropertiesTitle.Text = activity != null && !string.IsNullOrWhiteSpace(activity.DisplayName)
                ? activity.DisplayName + " · 属性" : "工作流属性";
            PropertiesTitle.ToolTip = PropertiesTitle.Text;
        }

        private void UpdateWorkflowTitle()
        {
            string name = string.IsNullOrEmpty(_currentWorkflowFile) ? "未命名工作流" : Path.GetFileName(_currentWorkflowFile);
            Title = name + (_hasUnsavedChanges ? " *" : string.Empty) + " - 工作流设计器";
        }

        private void HideRibbonTitleStrip(object sender, RoutedEventArgs e)
        {
            var ribbon = (Ribbon)sender;
            if (ribbon.Template.FindName("PART_TitlePanel", ribbon) is FrameworkElement titlePanel
                && VisualTreeHelper.GetParent(titlePanel) is DockPanel titleStrip)
            {
                // The stock template reserves caption height even when the quick access toolbar is empty.
                titleStrip.Visibility = Visibility.Collapsed;
            }
            if (ribbon.Template.FindName("titleBarBackground", ribbon) is FrameworkElement background)
                background.Visibility = Visibility.Collapsed;
        }

        private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
        {
            ToolboxPane.MaxWidth = Math.Max(ToolboxPane.MinWidth, Math.Min(340, (e.NewSize.Width - 270) / 2));
            PropertiesPane.MaxWidth = Math.Max(PropertiesPane.MinWidth, Math.Min(380, (e.NewSize.Width - 270) / 2));
        }

        private void ResizeToolbox(object sender, DragDeltaEventArgs e)
        {
            ToolboxPane.Width = Math.Max(ToolboxPane.MinWidth, Math.Min(ToolboxPane.MaxWidth, ToolboxPane.ActualWidth + e.HorizontalChange));
        }

        private void ResizeProperties(object sender, DragDeltaEventArgs e)
        {
            PropertiesPane.Width = Math.Max(PropertiesPane.MinWidth, Math.Min(PropertiesPane.MaxWidth, PropertiesPane.ActualWidth - e.HorizontalChange));
        }

        private void UpdateRuntimeHeightLimit(object sender, SizeChangedEventArgs e)
        {
            RuntimeTabs.MaxHeight = Math.Max(RuntimeTabs.MinHeight, e.NewSize.Height * 0.45);
        }

        private void ResizeRuntimePanel(object sender, DragDeltaEventArgs e)
        {
            RuntimeTabs.Height = Math.Max(RuntimeTabs.MinHeight, Math.Min(RuntimeTabs.MaxHeight, RuntimeTabs.ActualHeight - e.VerticalChange));
        }

        private void consoleExecutionLog_TextChanged(object sender, TextChangedEventArgs e)
        {
            ((TextBox)sender).ScrollToEnd();
        }

        private void InitializeActivitiesToolbox()
        {
            var warnings = new List<string>();
            try
            {
                WfToolboxBorder.Child = WorkflowToolbox.Load(warnings);
            }
            catch (Exception ex)
            {
                warnings.Add(ex.Message);
            }
            if (warnings.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, warnings), "活动工具箱配置警告", MessageBoxButton.OK, MessageBoxImage.Warning);
        }


        /// <summary>
        /// Retrieve Workflow Execution Logs and Workflow Execution Outputs
        /// </summary>
        private void FinishRun(string status, string output = null, Exception error = null)
        {
            _timer.Stop();
            FlushWorkflowOutput();
            _workflowOutput = null;
            _wfApp = null;
            _stopRequested = false;
            NotifyPropertyChanged(nameof(ExecutionLog));
            string result = error?.Message ?? output;
            if (!string.IsNullOrEmpty(result))
            {
                consoleOutput.AppendText(result + Environment.NewLine);
                consoleOutput.ScrollToEnd();
            }
            LabelStatusBar.Text = status;
            if (error != null)
            {
                RuntimePanel.IsExpanded = true;
                RuntimeTabs.SelectedItem = OutputTab;
            }
            CommandManager.InvalidateRequerySuggested();
        }

        private void FlushWorkflowOutput()
        {
            if (_workflowOutput == null || _workflowOutput.Pending.IsEmpty)
                return;

            var text = new StringBuilder();
            while (_workflowOutput.Pending.TryDequeue(out var chunk))
                text.Append(chunk);
            consoleOutput.AppendText(text.ToString());
            if (!_hasWorkflowOutput)
            {
                _hasWorkflowOutput = true;
                RuntimePanel.IsExpanded = true;
                RuntimeTabs.SelectedItem = OutputTab;
            }
            consoleOutput.ScrollToEnd();
        }

        private sealed class WorkflowOutputWriter : TextWriter
        {
            internal readonly ConcurrentQueue<string> Pending = new ConcurrentQueue<string>();

            public override Encoding Encoding => Encoding.UTF8;
            public override void Write(char value) => Pending.Enqueue(value.ToString());
            public override void Write(string value) => Pending.Enqueue(value);
            public override void WriteLine(string value) => Pending.Enqueue(value + NewLine);
        }

        private void CanRunWorkflow(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _wfApp == null;
        private void CanStopWorkflow(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _wfApp != null && !_stopRequested;

        #region Commands Handlers - Executed - New, Open, Save, Run

        /// <summary>
        /// Creates a new Workflow Application instance and executes the Current Workflow
        /// </summary>
        private void CmdWorkflowRun(object sender, ExecutedRoutedEventArgs e)
        {
            consoleOutput.Clear();
            _hasWorkflowOutput = false;
            _workflowOutput = new WorkflowOutputWriter();
            _executionLog = new CustomTrackingParticipant();
            NotifyPropertyChanged(nameof(ExecutionLog));
            try
            {
                _designer.Flush();
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(_designer.Text)))
                {
                    var workflow = ActivityXamlServices.Load(stream, new ActivityXamlServicesSettings { CompileExpressions = true });
                    _wfApp = new WorkflowApplication(workflow);
                }
                _wfApp.Extensions.Add(_executionLog);
                _wfApp.Extensions.Add(_workflowOutput);
                _wfApp.Completed = args => Dispatcher.BeginInvoke(new Action(() =>
                {
                    var error = args.TerminationException;
                    string output = args.Outputs == null ? null : string.Join(Environment.NewLine,
                        args.Outputs.Select(item => $"[{item.Key}] {item.Value}"));
                    FinishRun(error != null ? "运行失败" : args.CompletionState == ActivityInstanceState.Canceled ? "已停止" : "运行完成", output, error);
                }));
                _wfApp.Aborted = args => Dispatcher.BeginInvoke(new Action(() =>
                    FinishRun(_stopRequested ? "已停止" : "运行失败", error: _stopRequested ? null : args.Reason)));
                LabelStatusBar.Text = "运行中";
                RuntimeTabs.SelectedItem = ExecutionLogTab;
                _timer.Start();
                _wfApp.Run();
                CommandManager.InvalidateRequerySuggested();
            }
            catch (Exception ex)
            {
                FinishRun("运行失败", error: ex);
            }
        }

        /// <summary>
        /// Stops the Current Workflow
        /// </summary>
        private void CmdWorkflowStop(object sender, ExecutedRoutedEventArgs e)
        {
            if (_wfApp == null || _stopRequested)
                return;
            _stopRequested = true;
            LabelStatusBar.Text = "正在停止";
            CommandManager.InvalidateRequerySuggested();
            try
            {
                _wfApp.Abort("Stopped by user");
            }
            catch (WorkflowApplicationCompletedException)
            {
                // The completion callback already owns the final UI state.
            }
            catch (Exception ex)
            {
                FinishRun("停止失败", error: ex);
            }
        }


        /// <summary>
        /// Save the current state of a Workflow
        /// </summary>
        private void CmdWorkflowSave(object sender, ExecutedRoutedEventArgs e)
        {
            SaveWorkflow(saveAs: false);
        }

        private void CmdWorkflowSaveAs(object sender, ExecutedRoutedEventArgs e)
        {
            SaveWorkflow(saveAs: true);
        }

        private void SaveWorkflow(bool saveAs)
        {
            string path = _currentWorkflowFile;
            bool hasExistingPath = !string.IsNullOrEmpty(path);
            if (saveAs || !hasExistingPath)
            {
                var dialog = new SaveFileDialog
                {
                    Title = saveAs ? "另存为工作流" : "保存工作流",
                    Filter = "工作流 (*.xaml)|*.xaml",
                    DefaultExt = ".xaml"
                };
                if (hasExistingPath)
                {
                    dialog.FileName = Path.GetFileName(path);
                    dialog.InitialDirectory = Path.GetDirectoryName(path) ?? string.Empty;
                }
                if (dialog.ShowDialog(this) != true)
                    return;
                path = dialog.FileName;
            }
            try
            {
                _designer.Save(path);
                _currentWorkflowFile = path;
                _hasUnsavedChanges = false;
                UpdateWorkflowTitle();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "无法保存工作流", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }


        /// <summary>
        /// Creates a new Workflow Designer instance and loads the Default Workflow 
        /// </summary>
        private void CmdWorkflowNew(object sender, ExecutedRoutedEventArgs e)
        {
            LoadDesigner(null);
        }


        /// <summary>
        /// Loads a Workflow into a new Workflow Designer instance
        /// </summary>
        private void CmdWorkflowOpen(object sender, ExecutedRoutedEventArgs e)
        {            
            var dialog = new OpenFileDialog { Title = "打开工作流", Filter = "工作流 (*.xaml)|*.xaml" };
            if (dialog.ShowDialog(this) == true)
                LoadDesigner(dialog.FileName);
        }

        private void LoadDesigner(string path)
        {
            try
            {
                CustomWfDesigner.NewInstance(path);
                _currentWorkflowFile = path ?? string.Empty;
                AttachDesigner();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, path == null ? "无法新建工作流" : "无法打开工作流", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        #endregion


        #region INotify
        public event PropertyChangedEventHandler PropertyChanged;
        private void NotifyPropertyChanged(String propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (null != handler)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
        #endregion
    }
}
