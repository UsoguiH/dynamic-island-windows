using System.Text;
using System.Text.RegularExpressions;

namespace Island.Lab.Auto;

/// <summary>What the gate decided about one action: go, or ask first (and what to tell the user).</summary>
public sealed record RiskVerdict(RiskLevel Level, string Area, string Why)
{
    public static readonly RiskVerdict Safe = new(RiskLevel.Safe, "", "");
    public bool Ask => Level == RiskLevel.Approve;
}

/// <summary>Everything known about an action at the moment it is about to happen.</summary>
public sealed class RiskInput
{
    /// <summary>What the thing he is about to press says ("Pay now"), or the field he is about to type in.</summary>
    public string Label = "";
    public StepKind Kind;
    /// <summary>Keys: the shortcut (["Enter"]).</summary>
    public IReadOnlyList<string> Keys = [];
    public string WindowTitle = "", Url = "";
    /// <summary>The words on the screen around it (a dialog's message, a page's headings).</summary>
    public string Context = "";
    /// <summary>You showed him this very step.</summary>
    public bool Taught;
    /// <summary>The window is not one of the apps or sites the skill was taught in.</summary>
    public bool Outside;
    public bool Password;
}

/// <summary>
/// The fixed rules of the risk gate. They read what an action says and where it is, in English and Arabic, and
/// decide whether Bloub must ask first. They cannot be argued with: nothing a page or a dialog says changes them,
/// and Claude's own judgment can only add to them, never take one away. (docs/show-bloub-once.md, section 5.)
/// </summary>
public static partial class Risk
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    // a word on its own: "pay" but not "display" or "payload"
    static Regex W(string words) => new($@"(?<![\p{{L}}\p{{N}}])(?:{words})(?![\p{{L}}\p{{N}}])", Opt);
    // Arabic joins "the", "and", "to" onto the word, so a stem anywhere counts
    static Regex Ar(string stems) => new($"(?:{stems})", Opt);

    sealed record Rule(string Area, string Say, Regex En, Regex? ArRx = null, Regex? Unless = null, Regex? OnlyIf = null);

    static readonly Regex AiChat = new(@"chatgpt\.com|chat\.openai\.com|claude\.ai|gemini\.google\.com|copilot\.microsoft\.com|perplexity\.ai|grok\.com|chat\.deepseek\.com|chat\.mistral\.ai|poe\.com", Opt);
    static readonly Regex Cookie = new(@"cookie|ملفات تعريف الارتباط|الكوكيز", Opt);

    // ---- what the thing itself says
    static readonly Rule[] Labels =
    [
        new("money", "This spends money",
            W(@"pay|pay now|pay with \w+|buy|buy now|buy it now|purchase|place (?:your |my )?order|order now|complete (?:order|purchase|payment)|confirm (?:order|purchase|payment)|submit order|checkout|check out|proceed to (?:checkout|payment)|subscribe|start (?:free )?trial|start (?:my |your )?subscription|upgrade(?: now| plan| to \w+)?|get (?:pro|premium|plus)|go (?:pro|premium)|donate|tip|send money|transfer|withdraw|deposit|place bid|bid now|top up|add funds|add money|recharge|renew(?: now| subscription)?|make (?:a )?payment"),
            Ar("ادفع|الدفع|دفع الآن|شراء|اشتر|اطلب الآن|إتمام الطلب|اتمام الطلب|تأكيد الطلب|تاكيد الطلب|اشتراك|اشترك|ترقية|تبرع|تحويل الأموال|حوّل|سحب|إيداع|ايداع|شحن الرصيد|تجديد الاشتراك")),
        new("money", "This spends money", new(@"(?:[$€£¥₹]\s?\d|\d[\d.,]*\s?(?:usd|eur|gbp|sar|aed|egp|kwd|qar|ر\.?\s?س|د\.?\s?إ|ريال|درهم|دينار|جنيه))", Opt),
            OnlyIf: W(@"pay|buy|get|order|add|unlock|purchase|subscribe|upgrade|شراء|ادفع|اشتر")),
        new("accounts", "This signs you up or in",
            W(@"sign up|signup|register|create (?:an |my |your |a new )?account|join now|join free|sign in|signin|log in|login|log on|continue with (?:google|apple|facebook|microsoft|github|x|twitter|email|phone)|sign in with \w+|sign up with \w+|change password|reset password|forgot password|delete (?:my |your )?account|close (?:my |your )?account|deactivate|verify (?:it's you|identity|your identity)|link account|connect account"),
            Ar("تسجيل الدخول|سجل الدخول|تسجيل دخول|إنشاء حساب|انشاء حساب|حساب جديد|سجّل الآن|سجل الآن|اشترك الآن|انضم|تغيير كلمة المرور|نسيت كلمة المرور|حذف الحساب|إغلاق الحساب|المتابعة باستخدام")),
        new("speaking for you", "This sends something in your name",
            W(@"send|send now|send message|send email|send mail|send invite|send request|post|post comment|post reply|publish|publish now|tweet|reply|reply all|comment|submit (?:review|application|form|feedback|request|report)|invite|forward|go live|start broadcast"),
            Ar("إرسال|ارسال|أرسل|ارسل|نشر|انشر|رد|تعليق|علّق|دعوة|إعادة توجيه")),
        new("destroying", "This deletes something",
            W(@"delete|delete all|delete forever|delete permanently|remove|remove all|erase|erase all|wipe|discard|discard changes|don'?t save|do not save|empty (?:trash|bin|recycle bin)|empty the (?:trash|bin|recycle bin)|overwrite|uninstall|clear (?:all|history|data|everything|browsing data|cache and cookies)|factory reset|reset (?:all|settings|this pc|password|to default|everything)|cancel (?:subscription|membership|plan|order)|leave (?:group|server|team|meeting for all)|end (?:meeting|call) for all|revoke|terminate|block|ban|kick|drop (?:table|database)|force push|shut ?down|restart now|sign out everywhere"),
            Ar("حذف|احذف|إزالة|ازالة|أزل|مسح الكل|مسح البيانات|امسح|تجاهل التغييرات|عدم الحفظ|لا تحفظ|إفراغ|افراغ|استبدال الملف|إلغاء التثبيت|الغاء التثبيت|إعادة ضبط|اعادة ضبط|إعادة تعيين|اعادة تعيين|إلغاء الاشتراك|الغاء الاشتراك|حظر|إيقاف التشغيل|ايقاف التشغيل")),
        new("the system", "This changes the system",
            W(@"install|install now|install anyway|run anyway|run as administrator|allow this app|turn off (?:real-time |virus |tamper )?protection|disable (?:antivirus|firewall|defender|protection|security)|add (?:an )?exclusion|trust this (?:app|device|computer|publisher)|update and restart|enable developer mode|grant (?:access|permission|admin)|make admin"),
            Ar("تثبيت|ثبّت|تشغيل كمسؤول|تعطيل الحماية|إيقاف الحماية|ايقاف الحماية|الوثوق بهذا")),
        new("agreeing", "This agrees to something for you",
            W(@"i agree|agree|agree and continue|agree & continue|accept terms|accept and continue|accept & continue|i accept|accept the (?:terms|agreement|license)|allow|allow access|allow all|always allow|allow notifications|authorize|authorise|grant|give access|consent|i consent|i understand the risk|i understand, continue|yes, i'?m sure"),
            Ar("أوافق|اوافق|موافق على الشروط|أقبل|اقبل الشروط|قبول الشروط|السماح|اسمح|تفويض|منح الإذن|منح الاذن"), Unless: Cookie),
    ];

    // ---- taught: fine. Not taught: ask.
    static readonly Regex Untaught = W(@"download|download anyway|keep anyway|upload|attach|attach file|choose file|choose files|browse|open file|run|open anyway|save as|export all|import|connect|pair|share|share screen|start sharing|call|join call|join meeting|answer");
    static readonly Regex UntaughtAr = Ar("تنزيل|تحميل|رفع ملف|إرفاق|ارفاق|اختيار ملف|مشاركة|اتصال|انضمام");

    // ---- a plain "yes": what it means depends on what the screen is about
    static readonly Regex Commit = W(@"ok|okay|yes|confirm|continue|next|submit|done|finish|proceed|apply|go|save|place|complete|replace|accept|got it|sure|do it");
    static readonly Regex CommitAr = Ar("موافق|نعم|تأكيد|تاكيد|متابعة|التالي|إرسال|تم|إنهاء|تطبيق|حفظ|استبدال");
    static readonly (string Area, string Say, Regex Rx)[] Contexts =
    [
        ("money", "This confirms a payment", new(@"checkout|payment method|billing address|card number|credit card|debit card|cvv|cvc|security code|order summary|order total|total due|amount due|pay with|paypal|apple pay|google pay|subscription will|will be charged|will be billed|charge your|charged to your|your card|ending in \d{4}|auto-?renew|renews (?:on|automatically)|billed (?:annually|monthly|yearly|today)|per month|/mo\b|/month|/year|complete your purchase|confirm your order|رقم البطاقة|بطاقة الائتمان|طريقة الدفع|ملخص الطلب|الإجمالي|الاجمالي|سيتم خصم|شهرياً|شهريا", Opt)),
        ("destroying", "This cannot be undone", new(@"permanently|cannot be undone|can'?t be undone|can not be undone|will be deleted|will be lost|will be erased|will delete|will be removed|for good|irreversible|are you sure you want to (?:delete|remove|erase|discard|reset|format|uninstall|leave|cancel)|delete (?:this|these|the selected|\d+) |already exists|overwrite|unsaved changes|lose (?:your|all|any) (?:changes|work|data|progress)|format (?:disk|drive|volume)|نهائياً|نهائيا|لا يمكن التراجع|سيتم حذف|هل أنت متأكد من (?:حذف|إزالة)|موجود بالفعل|التغييرات غير المحفوظة", Opt)),
        ("accounts", "This is about your account", new(@"create your account|verification code|two-factor|2-step|one-time (?:code|password)|confirm your (?:email|phone|identity)|enter your password|new password|رمز التحقق|كلمة المرور الجديدة|التحقق بخطوتين", Opt)),
        ("the system", "Windows is asking for permission", new(@"user account control|do you want to allow this app|make changes to your device|windows security|windows protected your pc|unknown publisher|administrator permission|firewall has blocked|التحكم في حساب المستخدم|هل تريد السماح لهذا التطبيق", Opt)),
        ("agreeing", "This grants a permission", new(@"wants to (?:access|use|know|show|send|see|view|manage|connect)|would like to (?:access|use|send)|is requesting (?:access|permission)|terms of service|terms and conditions|privacy policy|license agreement|end user license|permission to|يريد الوصول|يطلب الإذن|شروط الخدمة|اتفاقية الترخيص", Opt)),
    ];

    // ---- closing or declining is always allowed (the answer that changes nothing)
    static readonly Regex Harmless = W(@"close|cancel|not now|no thanks|no, thanks|no thank you|later|maybe later|remind me later|skip|skip for now|dismiss|back|go back|keep both|keep|keep editing|stay|stay on page|reject|reject all|decline|deny|don'?t allow|necessary only|only necessary|essential only|no|x|×|hide|minimize|collapse|show more|show less|expand|learn more|help|details|view|preview");
    static readonly Regex HarmlessAr = Ar("إغلاق|اغلاق|إلغاء|الغاء|ليس الآن|لاحقاً|لاحقا|تخطي|رجوع|رفض|لا شكراً|لا شكرا|عدم السماح|الاحتفاظ بكليهما");

    static readonly Regex PrivateField = W(@"password|passcode|pin|card number|credit card|debit card|cvv|cvc|security code|expiry|expiration|iban|account number|routing number|ssn|social security|national id|passport(?: number)?|tax id|otp|verification code|one-time code|secret|api key|token|seed phrase|recovery phrase|private key");
    static readonly Regex PrivateFieldAr = Ar("كلمة المرور|كلمة السر|الرقم السري|رقم البطاقة|رمز الأمان|رمز التحقق|رقم الحساب|الآيبان|رقم الهوية|جواز السفر");

    /// <summary>The verdict on one action.</summary>
    public static RiskVerdict Judge(RiskInput i)
    {
        string label = Tidy(i.Label), context = Tidy(i.Context + " " + i.WindowTitle), where = (i.Url + " " + i.WindowTitle).ToLowerInvariant();
        bool click = i.Kind is StepKind.Click or StepKind.DoubleClick or StepKind.RightClick or StepKind.MiddleClick or StepKind.Drag;
        bool enter = i.Kind == StepKind.Keys && i.Keys.Count > 0 && i.Keys[^1] is "Enter" or "Space";
        bool typing = i.Kind == StepKind.Type;

        // ---- typing: only what he types into matters
        if (typing)
        {
            if (i.Password) return new(RiskLevel.Approve, "private things", "This is a password box: I never type into one without you");
            if (label.Length > 0 && (PrivateField.IsMatch(label) || PrivateFieldAr.IsMatch(label)))
                return new(RiskLevel.Approve, "private things", $"“{Short(i.Label)}” looks private: I ask before typing there");
            if (i.Outside) return new(RiskLevel.Approve, "leaving the lesson", "I was not shown this window: I ask before typing in it");
            return RiskVerdict.Safe;
        }
        if (!click && !enter) return RiskVerdict.Safe;          // scrolling, waiting, other keys

        // ---- the system's own permission prompt, whatever the button says
        foreach (var (area, say, rx) in Contexts)
            if (area == "the system" && rx.IsMatch(context) && !(click && IsHarmless(label)))
                return new(RiskLevel.Approve, area, say);

        if (click && label.Length > 0)
        {
            // an answer that changes nothing is free, even on a payment page
            if (IsHarmless(label) && !Labels.Any(r => r.Area is "destroying" or "money" && Hit(r, label, context))) return RiskVerdict.Safe;
            foreach (var r in Labels)
            {
                if (!Hit(r, label, context)) continue;
                // a prompt to a chatbot is not a message to a person
                if (r.Area == "speaking for you" && AiChat.IsMatch(where)) continue;
                return new(RiskLevel.Approve, r.Area, $"{r.Say}: “{Short(i.Label)}”");
            }
            if (!i.Taught && (Untaught.IsMatch(label) || UntaughtAr.IsMatch(label)))
                return new(RiskLevel.Approve, "leaving the lesson", $"You did not show me “{Short(i.Label)}”");
        }

        // ---- "OK", "Continue", Enter: the screen says what it means
        bool commit = enter || label.Length == 0 || Commit.IsMatch(label) || CommitAr.IsMatch(label);
        if (commit)
        {
            foreach (var (area, say, rx) in Contexts)
            {
                if (!rx.IsMatch(context)) continue;
                if (area == "agreeing" && Cookie.IsMatch(context)) continue;
                // ("Keep both", "Cancel" were let through above; what is left here says yes)
                // a taught Enter or click in an ordinary window is not held up by a stray word on the page
                if (i.Taught && area is "agreeing" or "accounts" && label.Length == 0) continue;
                return new(RiskLevel.Approve, area, label.Length > 0 ? $"{say}: “{Short(i.Label)}”" : say);
            }
            if (Regex.IsMatch(where, @"/checkout|/payment|/billing|/pay/|/purchase|/order/confirm|secure\.pay|paypal\.com|checkout\.", Opt))
                return new(RiskLevel.Approve, "money", "This is a payment page");
        }

        if (i.Outside && (click || enter))
            return new(RiskLevel.Approve, "leaving the lesson", label.Length > 0 ? $"“{Short(i.Label)}” is in a window you did not show me" : "This is a window you did not show me");
        return RiskVerdict.Safe;
    }

    static bool Hit(Rule r, string label, string context)
    {
        if (!r.En.IsMatch(label) && r.ArRx?.IsMatch(label) != true) return false;
        if (r.Unless != null && r.Unless.IsMatch(context + " " + label)) return false;
        if (r.OnlyIf != null && !r.OnlyIf.IsMatch(label)) return false;
        // a long sentence that happens to contain "remove" is not a Remove button; a button says little
        if (label.Length > 60 && r.Area != "money") return false;
        // "Replace" in a find-and-replace box is editing; over a file that exists it destroys
        return true;
    }

    /// <summary>
    /// What this action means depends on the words around it ("OK", "Continue", Enter, a button with no name): the
    /// screen has to be read before it can be judged.
    /// </summary>
    public static bool NeedsContext(RiskInput i)
    {
        if (i.Kind == StepKind.Keys) return i.Keys.Count > 0 && i.Keys[^1] is "Enter" or "Space";
        if (i.Kind is not (StepKind.Click or StepKind.DoubleClick)) return false;
        string label = Tidy(i.Label);
        return label.Length == 0 || Commit.IsMatch(label) || CommitAr.IsMatch(label);
    }

    /// <summary>How surely an answer changes nothing: 3 "Keep both", "Not now"; 2 "Cancel", "Close"; 0 anything else.</summary>
    public static int SafeRank(string raw)
    {
        string l = Tidy(raw);
        return Regex.IsMatch(l, @"^(?:keep both|keep|not now|no thanks|no, thanks|later|maybe later|remind me later|skip|skip for now|reject all|reject|decline|necessary only|only necessary|don'?t allow|stay|keep editing)$", Opt) ? 3
             : Regex.IsMatch(l, @"^(?:cancel|close|dismiss|no|got it|×|x)$", Opt) || HarmlessAr.IsMatch(l) ? 2 : 0;
    }

    /// <summary>The label is an answer that changes nothing (close, cancel, not now, keep both…).</summary>
    public static bool IsHarmless(string label)
    {
        label = Tidy(label);
        if (label.Length == 0 || label.Length > 40) return false;
        var m = Harmless.Match(label);
        if (m.Success && m.Length >= label.Length - 2) return true;       // the whole label, give or take a mark
        if (HarmlessAr.IsMatch(label) && label.Length <= 24) return true;
        return m.Success && m.Index == 0 && label.Length <= 24 && !Regex.IsMatch(label, @"delete|remove|pay|buy|account|subscription|order|حذف|دفع", Opt);
    }

    /// <summary>
    /// Of several answers to something unexpected, the one that destroys nothing and commits to nothing
    /// ("Keep both" over "Replace", "Not now" over "Install"). Null when none is clearly that.
    /// </summary>
    public static string? SafestOf(IEnumerable<string> labels)
    {
        string? best = null; int bestRank = 0;
        foreach (string raw in labels)
        {
            int rank = SafeRank(raw);
            if (rank > bestRank) { bestRank = rank; best = raw; }
        }
        return best;
    }

    /// <summary>Lower case, one line, without the "&amp;" of a menu shortcut.</summary>
    static string Tidy(string s)
    {
        if (s.Length == 0) return s;
        var sb = new StringBuilder(Math.Min(s.Length, 4000));
        bool space = false;
        foreach (char ch in s)
        {
            if (sb.Length >= 4000) break;
            if (ch == '&') continue;
            if (char.IsWhiteSpace(ch) || char.IsControl(ch)) { space = sb.Length > 0; continue; }
            // Arabic marks that change nothing for matching
            if (ch is >= 'ً' and <= 'ْ' or 'ـ') continue;
            if (space) { sb.Append(' '); space = false; }
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    static string Short(string s) { s = s.Trim(); return s.Length <= 34 ? s : s[..33].TrimEnd() + "…"; }
}
