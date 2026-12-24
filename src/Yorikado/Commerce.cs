using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using Yorikado.Core;

namespace Yorikado;

partial class Shell
{
    private string barCategory = "all";
    private Action? updateExtension;

    private string CText(string key, params object[] args) =>
        string.Format(T("c." + key), args);

    private void ResetCommerce()
    {
        barCategory = "all";
        updateExtension = null;
    }

    private FrameworkElement BarView()
    {
        var page = new Grid { Width = 1672, Height = 763 };
        Put(page, Txt(CText("bar"), 38, true), 56, 14);
        var filters = new StackPanel { Orientation = Orientation.Horizontal };
        Put(page, filters, 166, 18);
        var grid = new System.Windows.Controls.Primitives.UniformGrid
        {
            Rows = 2,
            Columns = 3,
            Width = 1020,
            Height = 652
        };
        Put(page, grid, 48, 79);
        var cart = Box(524, 636, Panel, 12, Clear);
        Put(page, cart, 1092, 87);
        var addButtons = new Dictionary<string, Button>();
        double scroll = 0;

        void ReloadCart(string? focus = null)
        {
            foreach (var p in session.Products)
                if (addButtons.TryGetValue(p.Id, out var add))
                    add.IsEnabled = session.Cart.GetValueOrDefault(p.Id) < p.Stock;
            cart.Child = CartPanel(scroll, y => scroll = y, focus, Change);
        }

        void Change(string id, int delta, string? focus)
        {
            if (!session.ChangeQuantity(id, delta))
            {
                Toast(CText("limit"));
                return;
            }
            ReloadCart(focus);
            if (focus != null && !session.Cart.ContainsKey(id) && addButtons.TryGetValue(id, out var add))
                FocusLater(add);
        }

        void SelectCategory(string key, bool focus)
        {
            if (focus && key == barCategory) return;
            barCategory = key;
            filters.Children.Clear();
            grid.Children.Clear();
            addButtons.Clear();

            foreach (string category in new[] { "all", "drinks", "food", "snacks" })
            {
                bool active = key == category;
                string name = CText(category);
                var text = Txt(name, 20, true, active ? Accent : Muted);
                var underline = Box(double.NaN, 2, active ? Accent : Clear, 0, Clear);
                underline.VerticalAlignment = VerticalAlignment.Bottom;
                var tab = GridOf(text, underline);
                tab.Height = 45;
                var button = Btn(tab, () => SelectCategory(category, true), double.NaN, 46, bg: Clear);
                button.Padding = new Thickness(5, 0, 5, 0);
                button.MinWidth = 44;
                button.Margin = new Thickness(0, 0, 34, 0);
                AutomationProperties.SetName(button, name);
                filters.Children.Add(button);
                if (focus && active) FocusLater(button);
            }

            foreach (var product in session.Products.Where(p => key == "all" || p.Category == key))
            {
                var add = ProductCard(product, () => Change(product.Id, 1, null));
                addButtons[product.Id] = add;
                add.IsEnabled = session.Cart.GetValueOrDefault(product.Id) < product.Stock;
                grid.Children.Add(add);
            }
            if (focus) AnimateIn(grid, 130, y: 4, opacity: .5);
        }

        SelectCategory(barCategory, false);
        ReloadCart();
        return page;
    }

    private static TextBlock CommerceFigure(string text, double size, bool bold = true, string color = White)
    {
        var label = Txt(text, size, bold, color);
        label.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        return label;
    }

    private Grid ProductPhoto(string id, double size)
    {
        // Preserve the full silhouette, fading only the edges of the studio backdrop.
        var photo = Art(id, size, size);
        photo.OpacityMask = Fade(true, (0, Clear), (.1, White), (.9, White), (1, Clear));
        var frame = GridOf(photo);
        frame.OpacityMask = Fade(false, (0, Clear), (.035, White), (.9, White), (1, Clear));
        return frame;
    }

    private Button ProductCard(Product product, Action add)
    {
        string name = CText(product.Id);
        var body = new Grid { Width = 324, Height = 310 };
        Put(body, ProductPhoto(product.Id, 244), 40, 4);
        Put(body, Txt(name, 21, true), 22, 237);
        Put(body, product.Stock > 0
            ? CommerceFigure(Money(product.Price), 19, false, Muted)
            : Txt(CText("stock"), 18, false, Muted), 22, 266);
        var affordance = Box(44, 44, "#2B2D31", 22, Clear);
        affordance.Child = Icon("plus", 22);
        Put(body, affordance, 260, 242);
        var button = Btn(body, add, 324, 310, bg: "#17181B", radius: 10);
        button.Margin = new Thickness(8);
        AutomationProperties.SetName(button, CText("plus") + " · " + name);
        AutomationProperties.SetHelpText(button, Money(product.Price));
        return button;
    }

    private Grid CartPanel(double offset, Action<double> remember, string? focus,
        Action<string, int, string?> change)
    {
        var panel = GridOf();
        Put(panel, Txt(CText("cart"), 28, true), 30, 25);
        var delivery = Row(9, Icon("monitor", 21, Muted), Txt(CText("delivery", DemoData.Station), 17, false, Muted));
        delivery.HorizontalAlignment = HorizontalAlignment.Right;
        delivery.VerticalAlignment = VerticalAlignment.Top;
        delivery.Margin = new Thickness(0, 33, 30, 0);
        panel.Children.Add(delivery);
        Put(panel, Box(464, 1, Line, 0, Clear), 30, 86);
        var lines = new StackPanel();
        var list = new ScrollViewer
        {
            Content = lines,
            Width = 484,
            Height = 355,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };
        list.ScrollChanged += (_, e) => remember(e.VerticalOffset);
        Put(panel, list, 30, 98);
        Button? requested = null;
        bool empty = session.Cart.Count == 0;
        if (empty)
        {
            var hint = new StackPanel { Width = 464 };
            var cart = Icon("cart", 38, Muted);
            cart.HorizontalAlignment = HorizontalAlignment.Center;
            cart.Margin = new Thickness(0, 0, 0, 16);
            hint.Children.Add(cart);
            var title = Txt(CText("empty"), 23, true);
            title.TextAlignment = TextAlignment.Center;
            hint.Children.Add(title);
            var help = Txt(CText("emptyHint"), 17, false, Muted);
            help.TextAlignment = TextAlignment.Center;
            help.Margin = new Thickness(0, 6, 0, 0);
            hint.Children.Add(help);
            Put(panel, hint, 30, 212);
        }

        foreach (var p in session.Products)
        {
            if (!session.Cart.TryGetValue(p.Id, out int count)) continue;
            var row = new Grid { Height = 117 };
            if (lines.Children.Count > 0)
                Put(row, Box(464, 1, Line, 0, Clear), 0, 0);
            Put(row, ProductPhoto(p.Id, 88), 0, 13);
            Put(row, Txt(CText(p.Id), 20, true), 108, 16);
            var amount = CommerceFigure(Money(p.Price * count), 21);
            amount.TextAlignment = TextAlignment.Right;
            amount.Width = 127;
            Put(row, amount, 337, 15);

            var minus = Btn(Icon("minus", 19), () => change(p.Id, -1, p.Id + "-"),
                44, 44, false, CText("minus") + " · " + CText(p.Id), Clear);
            var plus = Btn(Icon("plus", 19), () => change(p.Id, 1, p.Id + "+"),
                44, 44, false, CText("plus") + " · " + CText(p.Id), Clear);
            plus.IsEnabled = count < p.Stock;
            if (focus == p.Id + "+") requested = plus.IsEnabled ? plus : minus;
            if (focus == p.Id + "-") requested = minus;

            Put(row, Box(120, 40, "#27292D", 8, Clear), 108, 53);
            Put(row, minus, 108, 51);
            Put(row, plus, 184, 51);
            var units = CommerceFigure(count.ToString(), 18);
            units.TextAlignment = TextAlignment.Center;
            units.Width = 32;
            Put(row, units, 152, 60);
            lines.Children.Add(row);
        }
        list.Loaded += (_, _) =>
        {
            list.ScrollToVerticalOffset(offset);
            requested?.Focus();
        };

        Put(panel, Box(464, 1, Line, 0, Clear), 30, 463);
        Put(panel, Txt(CText("total"), 22, true), 30, 484);
        var total = CommerceFigure(Money(session.Total), 32);
        total.TextAlignment = TextAlignment.Right;
        total.Width = 214;
        Put(panel, total, 280, 475);
        bool shortfall = session.Total > session.Balance;
        if (shortfall)
            Put(panel, Txt(CText("short", Money(session.Total - session.Balance)), 17, false, Danger), 30, 516);
        bool ready = !empty && !shortfall;
        var submit = Btn(Txt(CText("buy"), 21, true, ready ? Ink : White),
            () => ConfirmOrder(Guid.NewGuid()), 464, 58, ready, bg: Line);
        submit.IsEnabled = ready;
        Put(panel, submit, 30, 548);
        return panel;
    }

    private void ConfirmOrder(Guid id, bool retry = false)
    {
        string summary = CText("delivery", DemoData.Station) + "  ·  " + Money(session.Total);
        if (retry) summary = CText("fail") + "\n" + summary;
        Dialog(CText("ask"), summary,
            (CText("confirm"), () =>
            {
                var result = session.Order(id);
                if (result == PurchaseResult.Success)
                {
                    Refresh();
                    Toast(CText("success"));
                }
                else if (result == PurchaseResult.Failed)
                {
                    ConfirmOrder(id, true);
                }
                else if (result != PurchaseResult.Duplicate) Toast(CommerceFailure(result, session.Total));
            }
        ),
            (CText("cancel"), () => { }
        ));
    }

    private string CommerceFailure(PurchaseResult result, int amount) => result switch
    {
        PurchaseResult.Insufficient => CText("short", Money(amount - session.Balance)),
        PurchaseResult.Empty => CText("empty"),
        PurchaseResult.Expired => CText("expired"),
        PurchaseResult.Unavailable => CText("unavailable"),
        _ => CText("fail")
    };

    private void TickExtension() => updateExtension?.Invoke();

    private void ShowExtension()
    {
        int selectedMinutes = 60;
        var id = Guid.NewGuid();
        var card = Box(740, 578, Panel, 14, Line);
        var inner = GridOf();
        card.Child = inner;
        Put(inner, Txt(CText("title"), 34, true), 39, 27);
        Put(inner, Btn(Icon("close", 24, Muted), CloseModal, 44, 44, false, CText("close"), Clear), 664, 26);
        var balance = Row(10, Icon("wallet", 22, Muted), Txt(CText("balance"), 19, false, Muted),
            CommerceFigure(Money(session.Balance), 19));
        Put(inner, balance, 39, 84);

        var plans = new List<(int Minutes, Border Tile, FrameworkElement Mark, Button Choice)>();
        Action<int>? onSelection = null;
        for (int i = 0; i < session.Plans.Count; i++)
        {
            int minutes = session.Plans[i];
            int price = ClubSession.Price(minutes);
            string duration = CText(minutes.ToString());
            var tile = Box(212, 128, Base, 8, Clear);
            var mark = Box(20, 20, Accent, 10, Clear);
            mark.Child = Icon("check", 14, Ink);
            var body = new Grid { Width = 212, Height = 128 };
            Put(body, tile, 0, 0);
            Put(body, Txt(duration, 23, true), 19, 14);
            Put(body, CommerceFigure(Money(price), 23), 19, 51);
            Put(body, CommerceFigure(CText("hourly", Money(price * 60 / minutes)), 16, false, Muted), 19, 87);
            Put(body, mark, 174, 18);
            var choose = Btn(body, () => onSelection?.Invoke(minutes), 212, 128, bg: Clear);
            AutomationProperties.SetName(choose, duration + " · " + Money(price));
            choose.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Left or Key.Right)) return;
                int next = Math.Clamp(plans.FindIndex(p => p.Minutes == minutes) + (e.Key == Key.Right ? 1 : -1),
                    0, plans.Count - 1);
                onSelection?.Invoke(plans[next].Minutes);
                plans[next].Choice.Focus();
                e.Handled = true;
            };
            plans.Add((minutes, tile, mark, choose));
            Put(inner, choose, 39 + i * 224, 139);
        }

        var current = CommerceFigure("", 37);
        var after = CommerceFigure("", 37, true, Accent);
        Put(inner, Txt(CText("now"), 18, false, Muted), 39, 298);
        Put(inner, Txt(CText("after"), 18, false, Muted), 487, 298);
        Put(inner, current, 39, 324);
        Put(inner, Icon("arrow", 30, Muted), 354, 334);
        Put(inner, after, 487, 324);
        Put(inner, Box(660, 1, Line, 0, Clear), 39, 397);
        var remainder = CommerceFigure("", 23);
        remainder.Width = 210;
        remainder.TextAlignment = TextAlignment.Right;
        var message = Txt("", 20);
        Put(inner, message, 39, 422);
        Put(inner, remainder, 489, 418);
        var caption = Txt("", 21, true, Ink);
        var submit = Btn(caption, () => { }, 660, 58, true);
        submit.Click += (_, _) => Buy();
        Put(inner, submit, 39, 479);

        void RefreshTime()
        {
            int seconds = session.Seconds;
            current.Text = TimeText(seconds);
            after.Text = TimeText(seconds + 60 * selectedMinutes);
        }

        void SelectPlan(int minutes)
        {
            selectedMinutes = minutes;
            foreach (var (value, tile, mark, choice) in plans)
            {
                bool selected = value == minutes;
                tile.Background = B(selected ? "#302321" : "#232529");
                tile.BorderBrush = B(selected ? Accent : Clear);
                tile.BorderThickness = new Thickness(selected ? 2 : 0);
                mark.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
                AutomationProperties.SetItemStatus(choice, selected ? CText("selected") : "");
            }
            int amount = ClubSession.Price(minutes);
            int left = session.Balance - amount;
            message.Text = left < 0 ? CText("short", Money(-left)) : CText("remainder");
            message.Foreground = B(left < 0 ? Danger : Muted);
            remainder.Text = left < 0 ? "" : Money(left);
            caption.Text = CText("extend", Money(amount));
            AutomationProperties.SetName(submit, caption.Text);
            submit.IsEnabled = left >= 0;
            RefreshTime();
        }

        void Buy()
        {
            if (!submit.IsEnabled) return;
            submit.IsEnabled = false;
            var result = session.Extend(id, selectedMinutes);
            if (result == PurchaseResult.Success)
            {
                CloseModal();
                Refresh();
                Toast(CText("extended"));
                return;
            }
            message.Text = CommerceFailure(result, ClubSession.Price(selectedMinutes));
            message.Foreground = B(Danger);
            remainder.Text = "";
            submit.IsEnabled = result == PurchaseResult.Failed;
        }

        onSelection = SelectPlan;
        SelectPlan(selectedMinutes);
        Modal(card);
        if (!visual) FocusLater(plans.First(p => p.Minutes == selectedMinutes).Choice);
        updateExtension = RefreshTime;
        modalClosed = () => updateExtension = null;
    }
}
