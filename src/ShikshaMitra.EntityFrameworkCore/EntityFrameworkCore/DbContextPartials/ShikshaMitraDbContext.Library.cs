using Microsoft.EntityFrameworkCore;
using ShikshaMitra.Library.Members;
using ShikshaMitra.Library.Notifications;
using ShikshaMitra.Library.Setting.BorrowingRules;
using ShikshaMitra.Library.Setting.ChargeCategory;
using ShikshaMitra.Library.Setting.GeneralSetting.BookCategory;
using ShikshaMitra.Library.Setting.GeneralSetting.LibraryTimings;
using ShikshaMitra.Library.Setting.Sections;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
    // ───────────────────────────────────────────────
    // Library — General Settings
    // ───────────────────────────────────────────────
    public DbSet<LibraryTiming> LibraryTimings => Set<LibraryTiming>();
    public DbSet<BookCategory> BookCategories => Set<BookCategory>();

    // ───────────────────────────────────────────────
    // Library — Charge Category
    // ───────────────────────────────────────────────
    public DbSet<LibraryChargeCategory> LibraryChargeCategories => Set<LibraryChargeCategory>();

    // ───────────────────────────────────────────────
    // Library — Borrowing Rules
    // ───────────────────────────────────────────────
    public DbSet<BorrowingRule> BorrowingRules => Set<BorrowingRule>();

    // ───────────────────────────────────────────────
    // Library — Sections
    // ───────────────────────────────────────────────
    public DbSet<LibrarySection> LibrarySections => Set<LibrarySection>();
    public DbSet<LibraryShelf> LibraryShelves => Set<LibraryShelf>();

    // ───────────────────────────────────────────────
    // Library — Books
    // ───────────────────────────────────────────────
    public DbSet<ShikshaMitra.Library.Books.Book> Books => Set<ShikshaMitra.Library.Books.Book>();
    public DbSet<ShikshaMitra.Library.Books.BookCopy> BookCopies => Set<ShikshaMitra.Library.Books.BookCopy>();
    public DbSet<ShikshaMitra.Library.Books.BookReservation> BookReservations => Set<ShikshaMitra.Library.Books.BookReservation>();
    public DbSet<ShikshaMitra.Library.Books.BookIssue> BookIssues => Set<ShikshaMitra.Library.Books.BookIssue>();
    public DbSet<ShikshaMitra.Library.Books.LibraryCharge> LibraryCharges => Set<ShikshaMitra.Library.Books.LibraryCharge>();

    // ───────────────────────────────────────────────
    // Library — Members
    // ───────────────────────────────────────────────
    public DbSet<LibraryMember> LibraryMembers => Set<LibraryMember>();

    // ───────────────────────────────────────────────
    // Library — Notifications
    // ───────────────────────────────────────────────
    public DbSet<LibraryNotificationSetting> LibraryNotificationSettings => Set<LibraryNotificationSetting>();
    public DbSet<LibraryNotificationHistory> LibraryNotificationHistories => Set<LibraryNotificationHistory>();
}
