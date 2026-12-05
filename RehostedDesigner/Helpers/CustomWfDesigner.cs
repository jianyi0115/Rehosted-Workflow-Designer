using Microsoft.CSharp.Activities;
using RehostedWorkflowDesigner.CSharpExpressionEditor;
using System;
using System.IO;
using System.Activities.Core.Presentation;
using System.Activities.Presentation;
using System.Activities.Presentation.View;
using System.Xml;

namespace RehostedWorkflowDesigner.Helpers
{
    /// <summary>
    /// Workflow Designer Wrapper
    /// </summary>
    static class CustomWfDesigner
    {
        private static WorkflowDesigner _wfDesigner;
        private const string DefaultWorkflow = "defaultWorkflowCSharp.xaml";
        private static bool metadataRegistered;

        /// <summary>
        /// Gets the current WorkflowDesigner Instance
        /// </summary>
        public static WorkflowDesigner Instance
        {
            get
            {
                if (_wfDesigner == null)
                    NewInstance();
                return _wfDesigner;
            }
        }

        public static void NewInstance(string sourceFile = null)
        {
            sourceFile = sourceFile ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultWorkflow);
            string language = new CSharpValue<string>().Language;
            const string editorProperty = "ExpressionActivityEditor.ExpressionActivityEditor";
            const string editorNamespace = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
            using (var reader = XmlReader.Create(sourceFile, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            {
                reader.MoveToContent();
                string workflowLanguage = reader.GetAttribute(editorProperty, editorNamespace);
                if (workflowLanguage == null && reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement)
                {
                    // WF serializes the attached property as a child element when saving a workflow.
                    reader.Read();
                    while (!reader.EOF && reader.Depth > 0)
                    {
                        if (reader.Depth == 1 && reader.IsStartElement(editorProperty, editorNamespace))
                        {
                            workflowLanguage = reader.ReadElementContentAsString();
                            break;
                        }
                        reader.Skip();
                    }
                }
                if (workflowLanguage?.Trim() != language)
                    throw new NotSupportedException("Only workflows marked for C# expressions are supported.");
            }

            if (!metadataRegistered)
            {
                new DesignerMetadata().Register();
                ExpressionTextBox.RegisterExpressionActivityEditor(language, typeof(RoslynExpressionEditor), CSharpExpressionHelper.CreateExpressionFromString);
                metadataRegistered = true;
            }

            var designer = new WorkflowDesigner();
            var configuration = designer.Context.Services.GetService<DesignerConfigurationService>();
            configuration.TargetFrameworkName = new System.Runtime.Versioning.FrameworkName(".NETFramework", new Version(4, 5));
            configuration.LoadingFromUntrustedSourceEnabled = true;
            designer.Context.Services.Publish<IExpressionEditorService>(new RoslynExpressionEditorService());
            designer.Load(sourceFile);
            _wfDesigner?.Context.Services.GetService<IExpressionEditorService>()?.CloseExpressionEditors();
            _wfDesigner = designer;
        }
    }
}
