using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace LayoutSwitcher
{
    internal sealed class EditableFocus : IDisposable
    {
        private readonly object nativeField = new object();
        private readonly AutoResetEvent changed = new AutoResetEvent(false);
        private volatile Approval approved;
        private volatile bool stopping;
        private Confirmation pending;
        private int revision;

        private sealed class Approval
        {
            public WindowsInput.Focus Focus;
            public int Revision, Tick;
            public int[] RuntimeId;
            public AccessibleTextFocus LegacyField;
            public object Identity;
        }

        private sealed class Confirmation
        {
            public WindowsInput.Focus Focus;
            public object Identity;
            public int BeforeCaret;
            public string Text;
            public readonly TaskCompletionSource<bool> Result = new TaskCompletionSource<bool>();
        }

        public EditableFocus()
        {
            var monitor = new Thread(Monitor) { IsBackground = true, Name = "Text field detection" };
            monitor.SetApartmentState(ApartmentState.MTA);
            monitor.Start();
        }

        public object ReadIdentity(WindowsInput.Focus focus)
        {
            if (!focus.IsValid)
                return null;

            bool? native = WindowsInput.IsNativeEditable(focus);
            if (native.HasValue)
                return native.Value ? nativeField : null;

            Approval snapshot = approved;
            if (snapshot != null && snapshot.Revision == Volatile.Read(ref revision) &&
                focus.SameTarget(snapshot.Focus) && unchecked(Environment.TickCount - snapshot.Tick) < 600)
                return snapshot.Identity;

            return null;
        }

        public bool Confirm(WindowsInput.Focus focus, object identity)
        {
            if (identity == nativeField)
                return WindowsInput.IsNativeEditable(focus) == true;

            return Request(focus, identity, -1, 55) != null;
        }

        public string ReadText(WindowsInput.Focus focus, object identity, int beforeCaret)
        {
            if (identity == nativeField && WindowsInput.UsesNativeText(focus))
                return WindowsInput.ReadNativeText(focus, beforeCaret);

            Confirmation request = Request(focus, identity, beforeCaret, 150);
            return request == null ? null : request.Text;
        }

        private Confirmation Request(WindowsInput.Focus focus, object identity, int beforeCaret, int timeout)
        {
            if (ReadIdentity(focus) != identity)
                return null;

            var request = new Confirmation { Focus = focus, Identity = identity, BeforeCaret = beforeCaret };
            Interlocked.Exchange(ref pending, request);
            changed.Set();

            // A slow or unresponsive provider must not block regular typing.
            var result = request.Result.Task;
            return result.Wait(timeout) && result.Result && ReadIdentity(focus) == identity ? request : null;
        }

        public void Invalidate()
        {
            Interlocked.Increment(ref revision);
            changed.Set();
        }

        private void Monitor()
        {
            AutomationFocusChangedEventHandler focusChanged = delegate { Invalidate(); };
            bool subscribed = false;
            try
            {
                var cache = new CacheRequest();
                cache.Add(AutomationElement.ProcessIdProperty);
                cache.Add(AutomationElement.ControlTypeProperty);
                cache.Add(AutomationElement.IsPasswordProperty);
                cache.Add(AutomationElement.IsEnabledProperty);
                cache.Add(AutomationElement.HasKeyboardFocusProperty);

                Automation.AddAutomationFocusChangedEventHandler(focusChanged);
                subscribed = true;
                while (!stopping)
                {
                    var request = Interlocked.Exchange(ref pending, null);
                    int currentRevision = Volatile.Read(ref revision);
                    int readStarted = Environment.TickCount;
                    WindowsInput.Focus focus = WindowsInput.ReadFocus();
                    bool? native = focus.IsValid ? WindowsInput.IsNativeEditable(focus) : false;
                    bool richTextRequest = native == true && request != null && request.BeforeCaret >= 0 &&
                        request.Identity == nativeField && request.Focus.SameTarget(focus);
                    int[] runtimeId = null;
                    bool allowLegacy = false;
                    AutomationElement element = !native.HasValue || richTextRequest
                        ? ReadEditableElement(focus, cache, out runtimeId, out allowLegacy) : null;
                    AccessibleTextFocus legacy = !native.HasValue && element == null && allowLegacy
                        ? AccessibleTextFocus.Read(focus) : null;

                    Approval previous = approved;
                    bool stillFocused = (runtimeId != null || legacy != null) && currentRevision == Volatile.Read(ref revision) &&
                        focus.SameTarget(WindowsInput.ReadFocus());
                    Approval current = stillFocused && !native.HasValue ? new Approval
                    {
                        Focus = focus,
                        Revision = currentRevision,
                        RuntimeId = runtimeId,
                        LegacyField = legacy,
                        Tick = readStarted,
                        Identity = previous != null && previous.Revision == currentRevision &&
                            focus.SameTarget(previous.Focus) && (legacy == null
                                ? SameId(runtimeId, previous.RuntimeId) : legacy.SameField(previous.LegacyField))
                            ? previous.Identity : new object()
                    } : null;
                    approved = current;

                    if (request != null)
                    {
                        bool confirmed = stillFocused && request.Focus.SameTarget(focus) &&
                            (richTextRequest || (current != null && current.Identity == request.Identity));
                        if (confirmed && request.BeforeCaret >= 0 && element != null)
                        {
                            request.Text = ReadAutomationText(element, request.BeforeCaret);
                            confirmed = currentRevision == Volatile.Read(ref revision) && focus.SameTarget(WindowsInput.ReadFocus());
                        }
                        request.Result.SetResult(confirmed);
                    }

                    changed.WaitOne(150);
                }
            }
            catch (Exception)
            {
                // Leave UI Automation fields ineligible if their focus can no longer be tracked.
            }
            finally
            {
                approved = null;
                if (subscribed)
                {
                    try { Automation.RemoveAutomationFocusChangedEventHandler(focusChanged); }
                    catch (Exception) { }
                }
            }
        }

        private static AutomationElement ReadEditableElement(WindowsInput.Focus focus, CacheRequest cache, out int[] runtimeId, out bool allowLegacy)
        {
            runtimeId = null;
            allowLegacy = false;
            try
            {
                AutomationElement element;
                using (cache.Activate())
                    element = AutomationElement.FocusedElement;

                if (element == null)
                    return null;

                var info = element.Cached;
                object isPassword = element.GetCachedPropertyValue(AutomationElement.IsPasswordProperty, true);
                if (info.ProcessId != focus.Process || !info.IsEnabled || !Equals(isPassword, false))
                    return null;

                // Some embedded browsers expose only a document wrapper through UI Automation.
                allowLegacy = info.ControlType == ControlType.Document || info.ControlType == ControlType.Group ||
                    info.ControlType == ControlType.Pane;
                if (!info.HasKeyboardFocus)
                    return null;

                object pattern;
                if (info.ControlType == ControlType.Edit)
                {
                    if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern) && ((ValuePattern)pattern).Current.IsReadOnly)
                        return null;
                }
                else if (info.ControlType == ControlType.ComboBox)
                {
                    // Search boxes with suggestions often expose a combo box as the focused text field.
                    if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern) || ((ValuePattern)pattern).Current.IsReadOnly ||
                        !element.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                        return null;
                }
                else if (info.ControlType == ControlType.Document || info.ControlType == ControlType.Group)
                {
                    if (!element.TryGetCurrentPattern(TextPattern.Pattern, out pattern) ||
                        !Equals(((TextPattern)pattern).DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute), false))
                        return null;
                }
                else
                    return null;

                runtimeId = element.GetRuntimeId();
                return element;
            }
            catch (Exception)
            {
                // Providers can disappear, reject access or time out during a focus change.
                return null;
            }
        }

        private static string ReadAutomationText(AutomationElement element, int beforeCaret)
        {
            try
            {
                object pattern;
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
                    return null;

                var selection = ((TextPattern)pattern).GetSelection();
                if (selection.Length != 1)
                    return null;

                TextPatternRange range = selection[0];
                if (beforeCaret > 0)
                {
                    if (range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) != 0 ||
                        range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -beforeCaret) != -beforeCaret)
                        return null;
                }

                if (!Equals(range.GetAttributeValue(TextPattern.IsReadOnlyAttribute), false))
                    return null;

                string text = range.GetText(WindowsInput.SelectionLimit + 1);
                return text.Length <= WindowsInput.SelectionLimit ? text : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool SameId(int[] first, int[] second)
        {
            if (first == null || second == null || first.Length != second.Length)
                return false;
            for (int i = 0; i < first.Length; i++)
            {
                if (first[i] != second[i])
                    return false;
            }
            return true;
        }

        public void Dispose()
        {
            stopping = true;
            changed.Set();
        }
    }
}
