using System.Runtime.CompilerServices;

namespace AlUmmahNow.Updates.Views;

/// <summary>What a screen reader calls a control, in both Linux apps: the only place that sets it (LinuxAccessibleNameTests).</summary>
public static class AccessibleName
{
    private static readonly ConditionalWeakTable<Gtk.DropDown, object> Described = new();

    /// <summary>
    /// Names <paramref name="widget"/> for screen readers, whatever text it shows. A GtkButton with a label is labelled by
    /// that label, a GtkDropDown by the item chosen in it, and any control by its mnemonic label; that relation comes
    /// before the label property in GTK's name computation (gtkatcontext.c, step 2.B before 2.C), so the property alone
    /// is not heard. The relation is dropped first. A button only adds it when it first makes its label, so changing the
    /// text later keeps the name: name the button again when what it says has changed. A GtkCheckButton has no such
    /// relation: its SetLabel writes the same property, so name it after its label is set.
    /// </summary>
    public static void Set(Gtk.Widget widget, string name)
    {
        Gtk.Internal.Accessible.ResetRelation(widget.Handle.DangerousGetHandle(), Gtk.AccessibleRelation.LabelledBy);
        Update(widget, Gtk.AccessibleProperty.Label, name);
        if (widget is Gtk.DropDown choice) DescribeChoice(choice);
    }

    /// <summary>The item chosen was a drop-down's name; it stays heard, as the description after the name it now has.</summary>
    private static void DescribeChoice(Gtk.DropDown choice)
    {
        if (!Described.TryAdd(choice, choice)) return;
        choice.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected-item") Describe();
        };
        Describe();

        void Describe() => Update(choice, Gtk.AccessibleProperty.Description, (choice.GetSelectedItem() as Gtk.StringObject)?.GetString() ?? "");
    }

    private static void Update(Gtk.Widget widget, Gtk.AccessibleProperty property, string text)
    {
        var values = new[] { new GObject.Value(text) };
        using var handle = GObject.Internal.ValueArray2OwnedHandle.Create(values);
        Gtk.Internal.Accessible.UpdateProperty(widget.Handle.DangerousGetHandle(), 1, new[] { property }, handle);
        GC.KeepAlive(values);
    }
}
