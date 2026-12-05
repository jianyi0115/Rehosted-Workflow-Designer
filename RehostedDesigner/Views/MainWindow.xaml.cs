using System;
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
using System.Activities.Presentation.Toolbox;
using System.Reflection;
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
        private ToolboxControl _wfToolbox;
        private CustomTrackingParticipant _executionLog;

        private string _currentWorkflowFile = string.Empty;
        private readonly DispatcherTimer _timer;
        private WorkflowDesigner _designer;
        private ModelService _modelService;
        private bool _hasUnsavedChanges;
        private bool _stopRequested;


        public MainWindow()
        {
            InitializeComponent();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (sender, args) => NotifyPropertyChanged(nameof(ExecutionLog));

            //load all available workflow activities from loaded assemblies 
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

        private void consoleExecutionLog_TextChanged(object sender, TextChangedEventArgs e)
        {
            ((TextBox)sender).ScrollToEnd();
        }

        /// <summary>
        /// Retrieves all Workflow Activities from the loaded assemblies and inserts them into a ToolboxControl 
        /// </summary>
        private void InitializeActivitiesToolbox()
        {
            try
            {
                _wfToolbox = new ToolboxControl();

                //load dependency
                AppDomain.CurrentDomain.Load("Twilio.Api");
                // load Custom Activity Libraries into current domain
                //AppDomain.CurrentDomain.Load("MeetupActivityLibrary");
                // load System Activity Libraries into current domain; uncomment more if libraries below available on your system
                AppDomain.CurrentDomain.Load("System.Activities");
                AppDomain.CurrentDomain.Load("System.ServiceModel.Activities");
                AppDomain.CurrentDomain.Load("System.Activities.Core.Presentation");
                //AppDomain.CurrentDomain.Load("Microsoft.Workflow.Management");
                //AppDomain.CurrentDomain.Load("Microsoft.Activities.Extensions");
                //AppDomain.CurrentDomain.Load("Microsoft.Activities");
                //AppDomain.CurrentDomain.Load("Microsoft.Activities.Hosting");
                //AppDomain.CurrentDomain.Load("Microsoft.PowerShell.Utility.Activities");
                //AppDomain.CurrentDomain.Load("Microsoft.PowerShell.Security.Activities");
                //AppDomain.CurrentDomain.Load("Microsoft.PowerShell.Management.Activities");
                //AppDomain.CurrentDomain.Load("Microsoft.PowerShell.Diagnostics.Activities");
                //AppDomain.CurrentDomain.Load("Microsoft.Powershell.Core.Activities");
                //AppDomain.CurrentDomain.Load("Microsoft.PowerShell.Activities");

                // get all loaded assemblies
                IEnumerable<Assembly> appAssemblies = AppDomain.CurrentDomain.GetAssemblies().OrderBy(a => a.GetName().Name);

                // check if assemblies contain activities
                var common = new ToolboxCategory("常用");
                foreach (var type in new[] { typeof(System.Activities.Statements.Sequence), typeof(System.Activities.Statements.Assign),
                    typeof(System.Activities.Statements.If), typeof(System.Activities.Statements.While), typeof(System.Activities.Statements.WriteLine) })
                    common.Add(new ToolboxItemWrapper(type));
                _wfToolbox.Categories.Add(common);

                foreach (Assembly activityLibrary in appAssemblies)
                {
                    var wfToolboxCategory = new ToolboxCategory(activityLibrary.GetName().Name);
                    var actvities = from
                                        activityType in activityLibrary.GetExportedTypes()
                                    where
                                        (activityType.IsSubclassOf(typeof(Activity))
                                        || activityType.IsSubclassOf(typeof(NativeActivity))
                                        || activityType.IsSubclassOf(typeof(DynamicActivity))
                                        || activityType.IsSubclassOf(typeof(ActivityWithResult))
                                        || activityType.IsSubclassOf(typeof(AsyncCodeActivity))
                                        || activityType.IsSubclassOf(typeof(CodeActivity))
                                        || activityType == typeof(System.Activities.Core.Presentation.Factories.ForEachWithBodyFactory<Type>)
                                        || activityType == typeof(System.Activities.Statements.FlowNode)
                                        || activityType == typeof(System.Activities.Statements.State)
                                        || activityType == typeof(System.Activities.Core.Presentation.FinalState)
                                        || activityType == typeof(System.Activities.Statements.FlowDecision)
                                        || activityType == typeof(System.Activities.Statements.FlowNode)
                                        || activityType == typeof(System.Activities.Statements.FlowStep)
                                        || activityType == typeof(System.Activities.Statements.FlowSwitch<Type>)
                                        || activityType == typeof(System.Activities.Statements.ForEach<Type>)
                                        || activityType == typeof(System.Activities.Statements.Switch<Type>)
                                        || activityType == typeof(System.Activities.Statements.TryCatch)
                                        || activityType == typeof(System.Activities.Statements.While))
                                        && activityType.IsVisible
                                        && activityType.IsPublic
                                        && !activityType.IsNested
                                        && !activityType.IsAbstract
                                        && (activityType.GetConstructor(Type.EmptyTypes) != null)
                                        && !activityType.Name.Contains('`') //optional, for extra cleanup
                                    orderby
                                        activityType.Name
                                    select
                                        new ToolboxItemWrapper(activityType);

                    actvities.ToList().ForEach(wfToolboxCategory.Add);                    

                    if (wfToolboxCategory.Tools.Count > 0)
                    {
                        _wfToolbox.Categories.Add(wfToolboxCategory);
                    }
                }
                //fixed ForEach
                _wfToolbox.Categories.Add(
                       new System.Activities.Presentation.Toolbox.ToolboxCategory
                       {
                           CategoryName = "CustomForEach",
                           Tools = {
                                new ToolboxItemWrapper(typeof(System.Activities.Core.Presentation.Factories.ForEachWithBodyFactory<>)),
                                new ToolboxItemWrapper(typeof(System.Activities.Core.Presentation.Factories.ParallelForEachWithBodyFactory<>))
                           }
                       }
                );

                WfToolboxBorder.Child = _wfToolbox;
            }
            catch(Exception ex)
            {
                MessageBox.Show(this, ex.Message, "无法加载活动", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }


        /// <summary>
        /// Retrieve Workflow Execution Logs and Workflow Execution Outputs
        /// </summary>
        private void FinishRun(string status, string output = null, Exception error = null)
        {
            _timer.Stop();
            _wfApp = null;
            _stopRequested = false;
            NotifyPropertyChanged(nameof(ExecutionLog));
            consoleOutput.Text = error?.Message ?? output ?? string.Empty;
            LabelStatusBar.Text = status;
            if (error != null)
            {
                RuntimePanel.IsExpanded = true;
                RuntimeTabs.SelectedItem = OutputTab;
                consoleOutput.ScrollToHome();
            }
            CommandManager.InvalidateRequerySuggested();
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
            string path = _currentWorkflowFile;
            if (string.IsNullOrEmpty(path))
            {
                var dialog = new SaveFileDialog { Title = "保存工作流", Filter = "工作流 (*.xaml)|*.xaml", DefaultExt = ".xaml" };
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
