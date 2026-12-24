using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Yorikado;

partial class Shell
{
    private enum LoginMode { Phone, Code, Register }

    private LoginMode loginMode;
    private string loginDigits = "";
    private string loginCode = "";
    private string loginNickname = "";
    private PasswordBox? loginPassword;
    private TextBox? revealedPassword;
    private bool focusLoginField;

    private void ResetLogin()
    {
        loginPassword?.Clear();
        revealedPassword?.Clear();
        loginPassword = null;
        revealedPassword = null;
        loginMode = station == null ? LoginMode.Phone : LoginMode.Code;
        loginDigits = loginCode = loginNickname = "";
        focusLoginField = false;
    }

    private void OpenLoginMode(LoginMode mode)
    {
        if (station != null || loginMode == mode) return;
        ResetLogin();
        loginMode = mode;
        focusLoginField = true;
        Refresh();
    }

    private FrameworkElement LoginView()
    {
        const double left = 112, width = 464;
        var form = new Grid { Width = 688, Height = 941 };
        bool byCode = loginMode == LoginMode.Code;
        bool creating = loginMode == LoginMode.Register;
        var title = Txt(T(creating ? "login.create" : "login.title"), 46, true);
        Put(form, title, left - 2, creating ? 158 : 177);
        var error = Txt("", 16, false, Danger);
        error.Width = width;
        AutomationProperties.SetAutomationId(error, "login.error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);

        void Tab(LoginMode mode, string key, double x)
        {
            bool selected = loginMode == mode;
            var caption = Txt(T(key), 20, selected, selected ? White : Muted);
            var button = Btn(caption, () => OpenLoginMode(mode), width / 2, 54, bg: Clear, radius: 5);
            AutomationProperties.SetName(button, T(key));
            AutomationProperties.SetAutomationId(button, key);
            button.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Left or Key.Right)) return;
                e.Handled = true;
                OpenLoginMode(e.Key == Key.Left ? LoginMode.Phone : LoginMode.Code);
            };
            Put(form, button, x, 259);
            if (selected) Put(form, Box(width / 2, 3, Accent, 1, Clear), x, 315);
        }

        if (station != null)
        {
            stationStatus = Txt("", 20, true);
            stationStatus.Width = width;
            stationStatus.TextWrapping = TextWrapping.Wrap;
            AutomationProperties.SetLiveSetting(stationStatus, AutomationLiveSetting.Polite);
            Put(form, stationStatus, left, 266);
        }
        else if (creating)
        {
            var notice = Txt(T("login.notice"), 16, false, Muted);
            notice.Width = width;
            notice.TextWrapping = TextWrapping.Wrap;
            Put(form, notice, left, 227);
        }
        else
        {
            Put(form, Box(width, 1, Line, 0, Clear), left, 317);
            Tab(LoginMode.Phone, "login.phoneTab", left);
            Tab(LoginMode.Code, "login.codeTab", left + width / 2);
        }

        void Field(string key, int y, Control editor, Button? action = null, TextBox? alternate = null)
        {
            string label = T(key == "login.phone" ? "login.phoneLabel" : key);
            Put(form, Txt(label, 17), left, y - 32);
            var row = new Grid { Width = width, Height = 60 };
            var frame = Box(width, 60, Panel, 7, "#393B40");
            row.Children.Add(frame);
            string hint = key switch
            {
                "login.phone" => T("login.phone"),
                "login.password" when creating => T("login.minimum"),
                _ => ""
            };
            var prompt = Txt(hint, 19, false, Muted);
            prompt.IsHitTestVisible = false;
            Put(row, prompt, 18, 16);

            void Style(Control input, string id)
            {
                input.Background = Brushes.Transparent;
                input.Foreground = B(White);
                input.BorderThickness = new Thickness(0);
                input.Padding = new Thickness(0);
                input.VerticalContentAlignment = VerticalAlignment.Center;
                input.FontFamily = title.FontFamily;
                input.FontSize = 19;
                input.Width = action == null ? 432 : 388;
                input.Height = 54;
                input.FocusVisualStyle = null;
                AutomationProperties.SetName(input, label);
                AutomationProperties.SetAutomationId(input, id);
                Put(row, input, 16, 3);
            }
            Style(editor, key);
            if (alternate != null) Style(alternate, key + ".plain");
            if (action != null) Put(row, action, 412, 8);
            void PaintBorder()
            {
                frame.BorderThickness = new Thickness(row.IsKeyboardFocusWithin ? 2 : 1);
                frame.BorderBrush = B(row.IsKeyboardFocusWithin ? Accent : row.IsMouseOver ? "#64666C" : "#393B40");
            }
            row.IsKeyboardFocusWithinChanged += (_, _) => PaintBorder();
            row.MouseEnter += (_, _) => PaintBorder();
            row.MouseLeave += (_, _) => PaintBorder();
            row.MouseLeftButtonDown += (_, _) =>
            {
                if (editor.Visibility == Visibility.Visible) editor.Focus();
                else alternate?.Focus();
            };

            void Watermark(bool empty)
            {
                prompt.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
                error.Text = "";
            }
            if (editor is TextBox field)
            {
                Watermark(field.Text.Length == 0);
                field.TextChanged += (_, _) => Watermark(field.Text.Length == 0);
            }
            if (editor is PasswordBox secret)
            {
                void UpdateSecret()
                {
                    using var value = secret.SecurePassword;
                    Watermark(value.Length == 0);
                }
                UpdateSecret();
                secret.PasswordChanged += (_, _) => UpdateSecret();
            }
            Put(form, row, left, y);
        }

        TextBox Input(int length, string value = "") => new()
        {
            MaxLength = length,
            Text = value,
            CaretBrush = B(White),
            SelectionBrush = B(Accent)
        };

        TextBox first;
        if (byCode)
        {
            var code = first = Input(6, loginCode);
            Put(form, Txt(T("login.code"), 17), left, 354);
            Put(form, CodeEntry(code, error), left, 386);
            if (station != null)
            {
                stationInput = code;
                stationError = error;
                code.IsUndoEnabled = false;
                var note = Txt(T("station.hint"), 18, false, Muted);
                note.Width = width;
                note.TextWrapping = TextWrapping.Wrap;
                Put(form, note, left, 506);
            }
            else
            {
                var demoLabel = Row(10, Icon("key", 20, Accent), Txt(T("login.demo"), 18, true));
                var demo = Btn(demoLabel, () =>
                {
                    code.Text = "070707";
                    code.Focus();
                    code.CaretIndex = code.Text.Length;
                }, width, 54, tip: T("login.demoTip"), bg: Panel, radius: 7);
                AutomationProperties.SetName(demo, T("login.demo"));
                AutomationProperties.SetAutomationId(demo, "login.demo");
                Put(form, demo, left, 506);
            }
        }
        else
        {
            var phone = first = Input(0);
            if (creating)
            {
                var name = first = Input(32, loginNickname);
                name.TextChanged += (_, _) => loginNickname = name.Text;
                Field("login.name", 318, name);
            }

            BindPhoneMask(phone);
            Field("login.phone", creating ? 426 : 386, phone);
            var password = new PasswordBox
            {
                MaxLength = 128,
                CaretBrush = B(White),
                SelectionBrush = B(Accent),
                PasswordChar = '●'
            };
            // Changing the interface language rebuilds the form. Conceal any revealed password.
            if (loginPassword != null)
            {
                password.Password = loginPassword.Password;
                loginPassword.Clear();
                revealedPassword?.Clear();
            }
            loginPassword = password;
            var plain = revealedPassword = Input(128);
            plain.IsUndoEnabled = false;
            plain.Visibility = Visibility.Collapsed;
            plain.TextChanged += (_, _) =>
            {
                if (plain.Visibility == Visibility.Visible) password.Password = plain.Text;
            };

            Button eye = null!;
            void Reveal()
            {
                bool show = plain.Visibility != Visibility.Visible;
                if (show)
                {
                    plain.Text = password.Password;
                    password.Visibility = Visibility.Collapsed;
                    plain.Visibility = Visibility.Visible;
                    plain.Focus();
                    plain.CaretIndex = plain.Text.Length;
                }
                else
                {
                    plain.Visibility = Visibility.Collapsed;
                    plain.Clear();
                    password.Visibility = Visibility.Visible;
                    password.Focus();
                }
                eye.Content = Icon(show ? "eyeoff" : "eye", 22, Muted);
                var hint = T(show ? "login.hide" : "login.show");
                eye.ToolTip = hint;
                AutomationProperties.SetName(eye, hint);
            }

            eye = Btn(Icon("eye", 22, Muted), Reveal, 44, 44, false, T("login.show"), Clear);
            AutomationProperties.SetAutomationId(eye, "login.eye");
            Field("login.password", creating ? 534 : 502, password, eye, plain);
        }

        void Submit()
        {
            if (session.SignedIn) return;
            if (station != null) { SubmitStationCode(); return; }
            if (byCode)
            {
                if (!session.LoginCode(loginCode))
                {
                    error.Text = T("login.badCode");
                    first.Focus();
                    first.SelectAll();
                    return;
                }
            }
            else
            {
                if (creating && string.IsNullOrWhiteSpace(loginNickname)) { error.Text = T("login.noName"); return; }
                if (loginDigits.Length != 10) { error.Text = T("login.invalidPhone"); return; }
                var secret = loginPassword?.Password ?? "";
                if (string.IsNullOrWhiteSpace(secret) || secret.Length < 4)
                {
                    error.Text = T(creating ? "login.shortPassword" : "login.badCredentials");
                    return;
                }
                bool valid = creating ? session.Register(loginDigits, secret, loginNickname)
                                      : session.LoginPhone(loginDigits, secret);
                if (!valid)
                {
                    error.Text = T(creating ? "login.exists" : "login.badCredentials");
                    return;
                }
            }
            EnterClub();
        }

        var actionTop = creating ? 636 : 610;
        Put(form, error, left, actionTop - 34);
        var submitLabel = T(creating ? "login.signUp" : "login.enter");
        var content = Row(13, Txt(submitLabel, 21, true, Ink), Icon("arrow", 23, Ink));
        var submit = Btn(content, Submit, width, 60, true, radius: 7);
        AutomationProperties.SetName(submit, submitLabel);
        AutomationProperties.SetAutomationId(submit, "login.submit");
        Put(form, submit, left, actionTop);

        if (station != null) stationSubmit = submit;
        else
        {
            var secondaryLabel = T(creating ? "login.back" : "login.create");
            var secondary = Btn(Txt(secondaryLabel, 18, true),
                () => OpenLoginMode(creating ? LoginMode.Phone : LoginMode.Register), 252, 46, bg: Clear);
            AutomationProperties.SetName(secondary, secondaryLabel);
            AutomationProperties.SetAutomationId(secondary, "login.secondary");
            Put(form, secondary, left + (width - 252) / 2, actionTop + 78);
        }
        form.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.OriginalSource is TextBox or PasswordBox)
            {
                e.Handled = true;
                if (!e.IsRepeat) Submit();
            }
        };
        if (focusLoginField)
        {
            focusLoginField = false;
            form.Loaded += (_, _) => first.Focus();
        }
        return form;
    }

    // The six cells mirror one native editor. Paste, selection, Tab and UI Automation
    // see a single value rather than six separate input fields.
    private FrameworkElement CodeEntry(TextBox code, TextBlock error)
    {
        const int count = 6;
        var row = new Grid { Width = 464, Height = 72 };
        code.BorderThickness = new Thickness(0);
        code.Background = code.Foreground = code.SelectionBrush = code.CaretBrush = Brushes.Transparent;
        code.FocusVisualStyle = null;
        code.AllowDrop = false;
        AutomationProperties.SetAutomationId(code, "login.code");
        AutomationProperties.SetName(code, T("login.code"));
        row.Children.Add(code);

        var cells = new Border[count];
        var digits = new TextBlock[count];
        for (var i = 0; i < count; i++)
        {
            digits[i] = Txt("", 29, true);
            digits[i].TextAlignment = TextAlignment.Center;
            cells[i] = Box(64, 72, Panel, 7, Line);
            cells[i].Child = digits[i];
            cells[i].IsHitTestVisible = false;
            Put(row, cells[i], i * 80, 0);
        }

        void Paint()
        {
            for (var i = 0; i < count; i++)
            {
                bool selected = code.IsKeyboardFocused && i >= code.SelectionStart &&
                    i < code.SelectionStart + code.SelectionLength;
                bool active = code.IsKeyboardFocused && code.SelectionLength == 0 &&
                    i == Math.Min(code.CaretIndex, count - 1);
                cells[i].BorderThickness = new Thickness(active ? 2 : 1);
                cells[i].BorderBrush = B(active || selected ? Accent : "#393B40");
                cells[i].Background = B(selected ? "#452A22" : Panel);
                digits[i].Text = i < code.Text.Length ? code.Text[i].ToString() : "";
            }
        }

        code.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            code.Focus();
            int slot = Math.Clamp((int)(e.GetPosition(code).X + 8) / 80, 0, count - 1);
            if (e.ClickCount > 1) code.SelectAll();
            else if (slot < code.Text.Length) code.Select(slot, 1);
            else code.CaretIndex = code.Text.Length;
        };
        code.PreviewTextInput += (_, e) =>
        {
            if (!e.Text.All(char.IsAsciiDigit)) { e.Handled = true; return; }
            if (code.Text.Length == count && code.SelectionLength == 0)
                code.Select(Math.Min(code.CaretIndex, count - 1), 1);
        };
        DataObject.AddPastingHandler(code, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string pasted ||
                !pasted.All(char.IsAsciiDigit) || pasted.Length > count)
            {
                e.CancelCommand();
                return;
            }
            if (pasted.Length == count) code.SelectAll();
        });
        code.TextChanged += (_, _) =>
        {
            loginCode = code.Text;
            error.Text = "";
            Paint();
        };
        code.SelectionChanged += (_, _) => Paint();
        code.IsKeyboardFocusedChanged += (_, _) => Paint();
        Paint();
        return row;
    }

    private void BindPhoneMask(TextBox field)
    {
        const string pattern = "+7 (___) ___-__-__";
        int[] slots = Enumerable.Range(0, pattern.Length).Where(i => pattern[i] == '_').ToArray();
        bool changing = false;
        bool countryPrefix = false;
        field.IsUndoEnabled = false;
        field.AllowDrop = false;

        int DigitAt(int column) => Math.Min(loginDigits.Length, slots.Count(i => i < column));

        void Paint(int cursor)
        {
            changing = true;
            var text = pattern.ToCharArray();
            for (int i = 0; i < loginDigits.Length; i++) text[slots[i]] = loginDigits[i];
            field.Text = loginDigits.Length == 0 ? "" : new string(text);
            field.CaretIndex = field.Text.Length == 0 ? 0 : cursor < slots.Length ? slots[cursor] : pattern.Length;
            changing = false;
        }

        void Edit(string input, Key key = Key.None)
        {
            int start = DigitAt(field.SelectionStart);
            int end = DigitAt(field.SelectionStart + field.SelectionLength);
            if (start == end && field.SelectionLength == 0)
            {
                if (key == Key.Back && start > 0) start--;
                if (key == Key.Delete && end < loginDigits.Length) end++;
            }
            string digits = new(input.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length == 11 && digits[0] is '7' or '8') digits = digits[1..];
            if (digits.Length == 10)
            {
                start = 0;
                end = loginDigits.Length;
            }
            if (digits.Length > 10 || (input.Length != 0 && digits.Length == 0)) return;
            if (start == 10 && digits.Length == 1 && loginDigits[0] is '7' or '8')
            {
                loginDigits = loginDigits[1..] + digits;
                Paint(10);
                return;
            }
            var value = loginDigits.Remove(start, end - start).Insert(start, digits);
            loginDigits = value[..Math.Min(value.Length, slots.Length)];
            Paint(Math.Min(start + digits.Length, loginDigits.Length));
        }

        field.PreviewTextInput += (_, e) =>
        {
            e.Handled = true;
            if (countryPrefix && e.Text == "7") { countryPrefix = false; return; }
            countryPrefix = loginDigits.Length == 0 && e.Text == "+";
            Edit(e.Text);
        };
        field.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Back or Key.Delete)
            {
                e.Handled = true;
                countryPrefix = false;
                Edit("", e.Key);
            }
        };
        DataObject.AddPastingHandler(field, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is string text) Edit(text);
            e.CancelCommand();
        });
        // Keep edits made by native accessibility tools or Cut in sync with the same model.
        field.TextChanged += (_, _) =>
        {
            if (changing) return;
            var value = field.Text.Trim();
            if (value.StartsWith("+7", StringComparison.Ordinal)) value = value[2..];
            var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length == 11 && digits[0] is '7' or '8') digits = digits[1..];
            loginDigits = digits[..Math.Min(digits.Length, slots.Length)];
            Paint(loginDigits.Length);
        };
        Paint(loginDigits.Length);
    }
}
