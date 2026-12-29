using Microsoft.EntityFrameworkCore;
using ParkingGent.Api.Domain;

namespace ParkingGent.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Parking> Parkings => Set<Parking>();
    public DbSet<ParkingStatus> Statuses => Set<ParkingStatus>();
    public DbSet<Measurement> Measurements => Set<Measurement>();
    public DbSet<SyncRun> Runs => Set<SyncRun>();
    public DbSet<EventEntity> Events => Set<EventEntity>();
    public DbSet<EventPlaceEntity> EventPlaces => Set<EventPlaceEntity>();
    public DbSet<TransitStopEntity> TransitStops => Set<TransitStopEntity>();
    public DbSet<TransitRouteEntity> TransitRoutes => Set<TransitRouteEntity>();
    public DbSet<TransitStopRouteEntity> TransitStopRoutes => Set<TransitStopRouteEntity>();
    public DbSet<TransitConnectionEntity> TransitConnections => Set<TransitConnectionEntity>();
    public DbSet<TransitShapePointEntity> TransitShapePoints => Set<TransitShapePointEntity>();
    public DbSet<StreetParkingTariff> StreetParkingTariffs => Set<StreetParkingTariff>();
    public DbSet<ManualParkingRate> ManualParkingRates => Set<ManualParkingRate>();
    public DbSet<FriendUser> FriendUsers => Set<FriendUser>();
    public DbSet<FriendLink> FriendLinks => Set<FriendLink>();
    public DbSet<FriendInterest> FriendInterests => Set<FriendInterest>();
    public DbSet<FavoriteParking> FavoriteParkings => Set<FavoriteParking>();
    public DbSet<FriendSession> FriendSessions => Set<FriendSession>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<CityParkingRate> CityParkingRates => Set<CityParkingRate>();
    public DbSet<ChatConversation> ChatConversations => Set<ChatConversation>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<ChatEvent> ChatEvents => Set<ChatEvent>();
    public DbSet<Linkup> Linkups => Set<Linkup>();
    public DbSet<PlaceLocation> Locations => Set<PlaceLocation>();
    public DbSet<EventTagDefinition> EventTagDefinitions => Set<EventTagDefinition>();
    public DbSet<LinkupParticipant> LinkupParticipants => Set<LinkupParticipant>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasPostgresExtension("vector");

        b.Entity<PlaceLocation>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Aliases).HasMaxLength(1000);
            e.Property(x => x.SearchKey).HasMaxLength(1400);
            e.Property(x => x.Source).HasMaxLength(20);
            e.Property(x => x.SourceId).HasMaxLength(60);
            e.Property(x => x.Embedding).HasColumnType("vector(1024)");
            e.HasIndex(x => new { x.Source, x.SourceId }).IsUnique();
            e.HasIndex(x => x.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
        });

        b.Entity<EventTagDefinition>(e =>
        {
            e.HasKey(x => x.Tag);
            e.Property(x => x.Tag).HasMaxLength(60);
            e.Property(x => x.Group).HasMaxLength(20);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Embedding).HasColumnType("vector(1024)");
            e.HasIndex(x => x.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
        });

        b.Entity<Parking>(e =>
        {
            e.HasIndex(p => p.Slug).IsUnique();
            e.HasIndex(p => p.ExternalId).IsUnique();
            e.Property(p => p.Slug).HasMaxLength(80);
            e.Property(p => p.ExternalId).HasMaxLength(300);
            e.Property(p => p.Name).HasMaxLength(200);
            e.Property(p => p.Address).HasMaxLength(300);
            e.Property(p => p.Url).HasMaxLength(500);
            e.Property(p => p.Operator).HasMaxLength(200);
            e.Property(p => p.OpeningHours).HasMaxLength(200);
            e.HasIndex(p => p.Kind);
            e.HasIndex(p => p.IsManual);
        });

        b.Entity<ParkingStatus>(e =>
        {
            // Eén stand per parking: de parkeer-id ís de sleutel.
            e.HasKey(s => s.ParkingId);
            e.HasOne(s => s.Parking).WithOne(p => p.Status)
                .HasForeignKey<ParkingStatus>(s => s.ParkingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.SourceTrend).HasMaxLength(40);
        });

        b.Entity<Measurement>(e =>
        {
            e.HasOne(m => m.Parking).WithMany(p => p.Measurements)
                .HasForeignKey(m => m.ParkingId).OnDelete(DeleteBehavior.Cascade);
            // Twee ophaalrondes binnen hetzelfde meetinterval van de stad leveren dezelfde meting;
            // die hoort er één keer te staan. Deze index maakt het ook de goedkoopste vraag die de
            // grafieken stellen: "alles van deze parking, nieuwste eerst".
            e.HasIndex(m => new { m.ParkingId, m.MeasuredAtUtc }).IsUnique();
            // Voor het opruimen van oude metingen over alle parkings heen.
            e.HasIndex(m => m.MeasuredAtUtc);
        });

        b.Entity<SyncRun>(e =>
        {
            e.HasIndex(r => r.StartedUtc);
            e.Property(r => r.Trigger).HasMaxLength(20);
            e.Property(r => r.Message).HasMaxLength(1000);
        });

        b.Entity<TransitStopEntity>(e =>
        {
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasMaxLength(120);
            e.Property(s => s.Name).HasMaxLength(250);
            e.HasIndex(s => s.Name);
        });

        b.Entity<TransitRouteEntity>(e =>
        {
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).HasMaxLength(120);
            e.Property(r => r.Name).HasMaxLength(250);
            e.Property(r => r.Mode).HasMaxLength(20);
            e.Property(r => r.Color).HasMaxLength(6);
        });

        b.Entity<TransitStopRouteEntity>(e =>
        {
            e.HasKey(x => new { x.StopId, x.RouteId });
            e.HasOne(x => x.Stop).WithMany(x => x.Routes).HasForeignKey(x => x.StopId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Route).WithMany(x => x.Stops).HasForeignKey(x => x.RouteId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TransitConnectionEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.TripId).HasMaxLength(160);
            e.Property(x => x.RouteId).HasMaxLength(120);
            e.Property(x => x.FromStopId).HasMaxLength(120);
            e.Property(x => x.ToStopId).HasMaxLength(120);
            e.Property(x => x.ServiceId).HasMaxLength(120);
            e.Property(x => x.ShapeId).HasMaxLength(160);
            e.HasIndex(x => new { x.FromStopId, x.DepartureSeconds });
            e.HasIndex(x => new { x.RouteId, x.TripId });
        });

        b.Entity<EventPlaceEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(60);
            e.Property(x => x.Name).HasMaxLength(500);
        });

        b.Entity<EventEntity>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(60);
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.Name).HasMaxLength(500);
            e.Property(x => x.CoverImageUrl).HasMaxLength(2000);
            e.Property(x => x.CoverPhotoId).HasMaxLength(60);
            e.Property(x => x.CoverAccessibilityCaption).HasMaxLength(1000);
            e.Property(x => x.DayTimeLabel).HasMaxLength(100);
            e.Property(x => x.PlaceId).HasMaxLength(60);
            e.Property(x => x.Kind).HasMaxLength(30);
            e.Property(x => x.SocialSummary).HasMaxLength(200);
            e.Property(x => x.TicketPriceLabel).HasMaxLength(100);
            e.Property(x => x.Tags).HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(x => x.Embedding).HasColumnType("vector(1024)");
            e.Property(x => x.EmbeddedHash).HasMaxLength(64);
            e.HasIndex(x => x.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
            e.HasOne(x => x.Place).WithMany(x => x.Events).HasForeignKey(x => x.PlaceId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.StartsAtUtc);
        });

        b.Entity<StreetParkingTariff>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Zone).HasMaxLength(20);
            e.Property(x => x.Period).HasMaxLength(10);
            e.Property(x => x.AmountEur).HasPrecision(8, 2);
            e.HasIndex(x => new { x.Zone, x.Period, x.Hours }).IsUnique();
        });

        b.Entity<ManualParkingRate>(e =>
        {
            e.HasKey(x => x.ParkingId);
            e.HasOne(x => x.Parking).WithOne(x => x.ManualRate)
                .HasForeignKey<ManualParkingRate>(x => x.ParkingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.WeekdayHourlyEur).HasPrecision(8, 2);
            e.Property(x => x.DaytimeMaximumEur).HasPrecision(8, 2);
            e.Property(x => x.NighttimeMaximumEur).HasPrecision(8, 2);
            e.Property(x => x.DailyMaximumEur).HasPrecision(8, 2);
            e.Property(x => x.WeekendHourlyEur).HasPrecision(8, 2);
        });

        b.Entity<FriendUser>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Username).HasMaxLength(40);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.PasswordHash).HasMaxLength(200);
            e.Property(x => x.AvatarDataUrl).HasMaxLength(150000);
            e.HasIndex(x => x.Username).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
        });

        b.Entity<FriendLink>(e =>
        {
            e.HasKey(x => new { x.RequesterId, x.AddresseeId });
            e.HasIndex(x => x.AddresseeId);
        });

        b.Entity<FriendInterest>(e =>
        {
            e.HasKey(x => new { x.UserId, x.EventId });
            e.Property(x => x.EventId).HasMaxLength(60);
            e.HasIndex(x => x.EventId);
        });

        b.Entity<FavoriteParking>(e =>
        {
            e.HasKey(x => new { x.UserId, x.ParkingId });
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Parking).WithMany().HasForeignKey(x => x.ParkingId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FriendSession>(e =>
        {
            e.HasKey(x => x.TokenHash);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<PasswordResetToken>(e =>
        {
            e.HasKey(x => x.TokenHash);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<CityParkingRate>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(80);
            e.Property(x => x.Name).HasMaxLength(120);
        });

        b.Entity<AuditLog>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Actor).HasMaxLength(200);
            e.Property(x => x.Action).HasMaxLength(60);
            e.Property(x => x.Target).HasMaxLength(300);
            e.HasIndex(x => x.AtUtc);
        });

        b.Entity<TransitShapePointEntity>(e =>
        {
            e.HasKey(x => new { x.ShapeId, x.Sequence });
            e.Property(x => x.ShapeId).HasMaxLength(160);
            e.HasIndex(x => x.ShapeId);
        });

        b.Entity<ChatConversation>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.GroupName).HasMaxLength(200);
            e.Property(x => x.GroupImageUrl).HasMaxLength(150000);
            e.HasIndex(x => x.CreatedAtUtc);
        });

        b.Entity<ChatMessage>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.Content).HasMaxLength(2000);
            e.HasOne(x => x.Conversation).WithMany(x => x.Messages)
                .HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ConversationId, x.SentAtUtc });
        });

        b.Entity<GroupMember>(e =>
        {
            e.HasKey(x => new { x.ConversationId, x.UserId });
            e.HasOne(x => x.Conversation).WithMany(x => x.GroupMembers)
                .HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
        });

        b.Entity<ChatEvent>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.EventId).HasMaxLength(60);
            e.HasOne(x => x.Conversation).WithMany()
                .HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ConversationId, x.SentAtUtc });
        });

        b.Entity<Linkup>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.PlaceName).HasMaxLength(200);
            e.Property(x => x.EventId).HasMaxLength(60);
            e.HasOne(x => x.Conversation).WithMany()
                .HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ConversationId, x.ScheduledAtUtc });
        });

        b.Entity<LinkupParticipant>(e =>
        {
            e.HasKey(x => new { x.LinkupId, x.UserId });
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Mode).HasMaxLength(16);
            e.Property(x => x.ParkingName).HasMaxLength(200);
            e.HasOne(x => x.Linkup).WithMany(x => x.Participants)
                .HasForeignKey(x => x.LinkupId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
