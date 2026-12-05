using System;
using System.Activities;
using System.Activities.Presentation;
using System.Activities.Presentation.Toolbox;
using System.Activities.Statements;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

namespace RehostedWorkflowDesigner.Helpers
{
    internal static class WorkflowToolbox
    {
        internal static ToolboxControl Load(ICollection<string> warnings)
        {
            var toolbox = new ToolboxControl();
            var config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
            var xml = config.GetSection("workflowToolbox")?.SectionInformation.GetRawXml();
            if (string.IsNullOrWhiteSpace(xml))
                return toolbox;

            foreach (var group in XElement.Parse(xml).Elements("category"))
            {
                var name = ((string)group.Attribute("name"))?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    warnings.Add("活动分组缺少名称 (category name)。");
                    continue;
                }

                var category = new ToolboxCategory(name);
                var added = new HashSet<Type>();
                foreach (var entry in group.Elements())
                {
                    bool scanAssembly = entry.Name == "assembly";
                    string value = ((string)entry.Attribute(scanAssembly ? "name" : "type"))?.Trim();
                    try
                    {
                        if ((entry.Name != "activity" && !scanAssembly) || string.IsNullOrEmpty(value))
                            throw new ArgumentException("请指定 activity type 或 assembly name。");

                        if (scanAssembly)
                        {
                            foreach (var type in Assembly.Load(value).GetExportedTypes()
                                .Where(type => !type.ContainsGenericParameters && IsToolboxItem(type))
                                .OrderBy(type => type.Name, StringComparer.Ordinal))
                            {
                                if (added.Add(type))
                                    category.Add(new ToolboxItemWrapper(type));
                            }
                        }
                        else
                        {
                            var type = Type.GetType(value, throwOnError: true);
                            if (!IsToolboxItem(type))
                                throw new ArgumentException("该类型不是可用的工作流活动或模板。");
                            if (added.Add(type))
                                category.Add(new ToolboxItemWrapper(type));
                        }
                    }
                    catch (Exception ex) when (ex is IOException || ex is TypeLoadException || ex is ReflectionTypeLoadException
                        || ex is BadImageFormatException || ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException)
                    {
                        warnings.Add($"{name} / {value ?? entry.Name.LocalName}: {ex.Message}");
                    }
                }
                if (category.Tools.Count > 0)
                    toolbox.Categories.Add(category);
            }
            toolbox.Loaded += SetInitialExpansion;
            return toolbox;
        }

        private static void SetInitialExpansion(object sender, RoutedEventArgs e)
        {
            var toolbox = (ToolboxControl)sender;
            toolbox.Loaded -= SetInitialExpansion;
            toolbox.Dispatcher.InvokeAsync(() =>
            {
                var tree = FindCategoryTree(toolbox);
                if (tree == null)
                    return;

                foreach (var category in toolbox.Categories)
                {
                    if (tree.ItemContainerGenerator.ContainerFromItem(category) is TreeViewItem item)
                        item.IsExpanded = string.Equals(category.CategoryName, "Common", StringComparison.OrdinalIgnoreCase);
                }
            }, DispatcherPriority.Loaded);
        }

        private static TreeView FindCategoryTree(DependencyObject parent)
        {
            if (parent is TreeView tree && tree.Items.Count > 0 && tree.Items[0] is ToolboxCategory)
                return tree;

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var childTree = FindCategoryTree(VisualTreeHelper.GetChild(parent, i));
                if (childTree != null)
                    return childTree;
            }
            return null;
        }

        private static bool IsToolboxItem(Type type)
        {
            return type.IsClass && type.IsVisible && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) != null
                && (typeof(IActivityTemplateFactory).IsAssignableFrom(type) || typeof(Activity).IsAssignableFrom(type)
                    || typeof(FlowNode).IsAssignableFrom(type) || type == typeof(State)
                    || type == typeof(System.Activities.Core.Presentation.FinalState));
        }
    }
}
