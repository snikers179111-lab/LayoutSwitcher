using System;
using System.Runtime.InteropServices;
using Accessibility;

namespace LayoutSwitcher
{
    internal sealed class AccessibleTextFocus
    {
        private readonly IntPtr window;
        private readonly int uniqueId;

        private AccessibleTextFocus(IntPtr window, int uniqueId)
        {
            this.window = window;
            this.uniqueId = uniqueId;
        }

        public bool SameField(AccessibleTextFocus other)
        {
            return other != null && window == other.window && uniqueId == other.uniqueId;
        }

        public static AccessibleTextFocus Read(WindowsInput.Focus target)
        {
            const uint clientObject = 0xFFFFFFFC; // OBJID_CLIENT
            Guid iid = typeof(IAccessible).GUID;
            try
            {
                object root;
                if (AccessibleObjectFromWindow(target.Target, clientObject, ref iid, out root) != 0)
                    return null;

                var current = root as IAccessible;
                for (int level = 0; level < 8 && current != null; level++)
                {
                    object focus = current.accFocus;
                    if (focus is int)
                    {
                        int id = (int)focus;
                        if (!IsEditable(current, id))
                            return null;

                        var editor = id == 0 ? current : current.get_accChild(id) as IAccessible;
                        int stableId;
                        IntPtr owner;
                        return editor != null && ReadEditableId(editor, out stableId) && WindowFromAccessibleObject(editor, out owner) == 0 &&
                            (owner == target.Window || owner == target.Target || IsChild(target.Target, owner))
                            ? new AccessibleTextFocus(owner, stableId) : null;
                    }
                    current = focus as IAccessible;
                }
            }
            catch (Exception)
            {
                // The accessible element or its window may disappear during a focus change.
            }
            return null;
        }

        private static bool IsEditable(IAccessible element, int child)
        {
            const int textRole = 0x2A; // ROLE_SYSTEM_TEXT
            const int groupRole = 0x14;
            const int focused = 0x00000004;
            const int unavailable = 0x00000001;
            const int readOnly = 0x00000040;
            const int invisible = 0x00008000;
            const int protectedField = 0x20000000;

            object state = element.get_accState(child);
            object role = element.get_accRole(child);
            return (Equals(role, textRole) || Equals(role, groupRole)) && state is int &&
                ((int)state & (focused | unavailable | readOnly | invisible | protectedField)) == focused;
        }

        private static bool ReadEditableId(IAccessible element, out int id)
        {
            id = 0;
            var service = element as IAccessibleServices;
            if (service == null)
                return false;

            Guid accessible = typeof(IAccessible).GUID;
            Guid accessible2 = new Guid("E89F726E-C4F4-4C19-BB19-B647D7FA8478");
            IntPtr extension;
            if (service.QueryService(ref accessible, ref accessible2, out extension) != 0 || extension == IntPtr.Zero)
                return false;

            try
            {
                // IAccessible2 inherits the 28 slots of IUnknown, IDispatch and IAccessible.
                const int inheritedSlots = 28;
                const int editable = 0x8; // IA2_STATE_EDITABLE
                const int defunct = 0x4;
                int states;
                return ReadIntegerProperty(extension, inheritedSlots + 7, out states) &&
                    (states & (editable | defunct)) == editable &&
                    ReadIntegerProperty(extension, inheritedSlots + 13, out id) && id != 0;
            }
            finally
            {
                Marshal.Release(extension);
            }
        }

        private static bool ReadIntegerProperty(IntPtr instance, int slot, out int value)
        {
            IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            var getter = (ReadInteger)Marshal.GetDelegateForFunctionPointer(address, typeof(ReadInteger));
            return getter(instance, out value) == 0;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ReadInteger(IntPtr instance, out int value);

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAccessibleServices
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid interfaceId, out IntPtr result);
        }

        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr window, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object element);
        [DllImport("oleacc.dll")] private static extern int WindowFromAccessibleObject(IAccessible element, out IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr window);
    }
}
