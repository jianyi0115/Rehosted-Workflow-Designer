using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Highlighting;
using Microsoft.CodeAnalysis.CSharp;
using RehostedWorkflowDesigner.Helpers;
using System;
using System.Activities.Presentation.View;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RehostedWorkflowDesigner.CSharpExpressionEditor
{
    public class RoslynExpressionEditorInstance : TextEditor, IExpressionEditorInstance
    {
        private CompletionWindow completionWindow;
        private readonly CSharpCompletionContext context;
        private CancellationTokenSource completionRequest;
        private bool closed;

        internal RoslynExpressionEditorInstance(Size initialSize, string text, CSharpCompletionContext context)
        {
            this.context = context;
            this.Text = text ?? string.Empty;
            if (!initialSize.IsEmpty)
            {
                this.Width = initialSize.Width;
                this.Height = initialSize.Height;
            }
            this.TextArea.TextEntered += TextArea_TextEntered;
            this.TextArea.PreviewKeyDown += TextArea_PreviewKeyDown;
            this.TextArea.GotKeyboardFocus += TextArea_GotFocus;
            this.TextArea.LostKeyboardFocus += TextArea_LostFocus;

            this.SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("C#");
            this.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            this.FontSize = 12;
        }

        private void TextArea_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
                e.Handled = GlobalIntellisense();
            else if (e.Key == Key.Escape && completionRequest != null)
            {
                CancelCompletion();
                e.Handled = true;
            }
        }

        private void TextArea_TextEntered(object sender, TextCompositionEventArgs e)
        {
            if (e.Text == ".")
                ShowCompletionAsync(true);
            else if (completionWindow == null && e.Text.Length > 0 && e.Text.All(SyntaxFacts.IsIdentifierPartCharacter))
                ShowCompletionAsync(false, matchPrefix: true);
        }

        private async void ShowCompletionAsync(bool memberOnly, bool matchPrefix = false)
        {
            if (closed || SelectionLength != 0)
                return;
            string text = Text;
            int caret = CaretOffset;
            int start = caret;
            int end = caret;
            while (start > 0 && SyntaxFacts.IsIdentifierPartCharacter(text[start - 1]))
                start--;
            if (start > 0 && text[start - 1] == '@')
                start--;
            while (end < text.Length && SyntaxFacts.IsIdentifierPartCharacter(text[end]))
                end++;
            string typedPrefix = text.Substring(start, caret - start);
            int identifierStart = start < caret && text[start] == '@' ? start + 1 : start;
            if (matchPrefix && (identifierStart == caret || !SyntaxFacts.IsIdentifierStartCharacter(text[identifierStart])))
                return;

            CancelCompletion();
            var request = new CancellationTokenSource();
            completionRequest = request;
            var cancellation = request.Token;
            var dispatcher = Dispatcher;
            var version = Document.Version;

            try
            {
                var symbols = await Task.Run(() =>
                {
                    var candidates = context.FindSymbols(text, start, end, memberOnly, cancellation);
                    return matchPrefix ? candidates.Where(symbol => CSharpCompletionContext.Escape(symbol.Name)
                        .StartsWith(typedPrefix, StringComparison.OrdinalIgnoreCase)).ToArray() : candidates;
                }, cancellation).ConfigureAwait(false);
                await dispatcher.InvokeAsync(() =>
                {
                    if (symbols.Length == 0 || cancellation.IsCancellationRequested || !IsKeyboardFocusWithin
                        || !ReferenceEquals(Document.Version, version) || CaretOffset != caret || SelectionLength != 0)
                        return;

                    var window = new CompletionWindow(TextArea) { StartOffset = start, EndOffset = end };
                    foreach (var group in symbols.GroupBy(symbol => symbol.Name))
                        window.CompletionList.CompletionData.Add(new QueryCompletionData(CSharpCompletionContext.Escape(group.Key), group.ToArray()));
                    window.Closed += (sender, args) => completionWindow = null;
                    completionWindow = window;
                    window.Show();
                    window.CompletionList.SelectItem(typedPrefix);
                }, System.Windows.Threading.DispatcherPriority.Normal, cancellation).Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
            }
            finally
            {
                try
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (completionRequest == request)
                            completionRequest = null;
                    }).Task.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (dispatcher.HasShutdownStarted)
                {
                }
                finally
                {
                    request.Dispose();
                }
            }
        }

        internal void CancelCompletion()
        {
            completionRequest?.Cancel();
            completionWindow?.Close();
        }

        private void TextArea_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            GotAggregateFocus?.Invoke(this, EventArgs.Empty);
        }

        private void TextArea_LostFocus(object sender, RoutedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed || HasAggregateFocus)
                    return;
                CancelCompletion();
                LostAggregateFocus?.Invoke(this, EventArgs.Empty);
            }));
        }

        #region IExpressionEditorInstance implicit

        public bool AcceptsReturn { get; set; }

        public bool AcceptsTab { get; set; }

        public bool HasAggregateFocus
        {
            get
            {
                return IsKeyboardFocusWithin || (completionWindow?.IsKeyboardFocusWithin ?? false);
            }
        }

        public Control HostControl
        {
            get
            {
                return this;
            }
        }

        public int MaxLines { get; set; }

        public int MinLines { get; set; }

        public event EventHandler Closing;
        public event EventHandler GotAggregateFocus;
        public event EventHandler LostAggregateFocus;

        public bool CanCompleteWord()
        {
            return true;
        }

        public bool CanCopy()
        {
            return true;
        }

        public bool CanCut()
        {
            return true;
        }

        public bool CanDecreaseFilterLevel()
        {
            return true;
        }

        public bool CanGlobalIntellisense()
        {
            return true;
        }

        public bool CanIncreaseFilterLevel()
        {
            return true;
        }

        public bool CanParameterInfo()
        {
            return true;
        }

        public bool CanPaste()
        {
            return true;
        }

        public bool CanQuickInfo()
        {
            return true;
        }

        public void ClearSelection()
        {
            Select(CaretOffset, 0);
        }

        public void Close()
        {
            if (closed)
                return;
            closed = true;
            CancelCompletion();
            TextArea.TextEntered -= TextArea_TextEntered;
            TextArea.PreviewKeyDown -= TextArea_PreviewKeyDown;
            TextArea.GotKeyboardFocus -= TextArea_GotFocus;
            TextArea.LostKeyboardFocus -= TextArea_LostFocus;
            Closing?.Invoke(this, EventArgs.Empty);
        }

        public bool CompleteWord()
        {
            return GlobalIntellisense();
        }

        public string GetCommittedText()
        {
            return this.Text;
        }

        public bool GlobalIntellisense()
        {
            if (closed)
                return false;
            ShowCompletionAsync(false);
            return true;
        }
        public bool DecreaseFilterLevel()
        {
            return true;
        }

        public bool IncreaseFilterLevel()
        {
            return true;
        }

        public bool ParameterInfo()
        {
            return true;
        }

        public bool QuickInfo()
        {
            return true;
        }

        #endregion

        #region IExpressionEditorInstance explicit

        void IExpressionEditorInstance.Focus()
        {
            base.Focus();
        }

        bool IExpressionEditorInstance.Cut()
        {
            base.Cut();
            return true;
        }

        bool IExpressionEditorInstance.Copy()
        {
            base.Copy();
            return true;
        }

        bool IExpressionEditorInstance.Paste()
        {
            base.Paste();
            return true;
        }

        bool IExpressionEditorInstance.Undo()
        {
            return base.Undo();
        }

        bool IExpressionEditorInstance.Redo()
        {
            return base.Redo();
        }

        bool IExpressionEditorInstance.CanUndo()
        {
            return base.CanUndo;
        }

        bool IExpressionEditorInstance.CanRedo()
        {
            return base.CanRedo;
        }

        event EventHandler IExpressionEditorInstance.TextChanged
        {
            add
            {
                base.TextChanged += value;
            }

            remove
            {
                base.TextChanged -= value;
            }
        }

        string IExpressionEditorInstance.Text
        {
            get
            {
                return base.Text;
            }

            set
            {
                base.Text = value;
            }
        }

        ScrollBarVisibility IExpressionEditorInstance.VerticalScrollBarVisibility
        {
            get
            {
                return base.VerticalScrollBarVisibility;
            }

            set
            {
                base.VerticalScrollBarVisibility = value;
            }
        }

        ScrollBarVisibility IExpressionEditorInstance.HorizontalScrollBarVisibility
        {
            get
            {
                return base.HorizontalScrollBarVisibility;
            }

            set
            {
                base.HorizontalScrollBarVisibility = value;
            }
        }


        #endregion
    }
}
