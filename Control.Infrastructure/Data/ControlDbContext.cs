using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Control.Core.Entities;
using Control.Core.Policies;

namespace Control.Infrastructure.Data;

public class ControlDbContext : IdentityDbContext<User>
{
    public ControlDbContext(DbContextOptions<ControlDbContext> options)
        : base(options)
    {
    }

    // DbSets (Таблицы)
    public DbSet<Imm> Imms { get; set; }
    public DbSet<Mold> Molds { get; set; }
    public DbSet<Core.Entities.ShiftTask> ShiftTasks { get; set; }
    public DbSet<Template> Templates { get; set; }
    public DbSet<Event> Events { get; set; }
    public DbSet<DowntimeReason> DowntimeReasons { get; set; }
    public DbSet<Telemetry> Telemetry { get; set; }
    public DbSet<TelemetryStream> TelemetryStreams { get; set; }
    public DbSet<ImmStatusHistory> ImmStatusHistory { get; set; }
    public DbSet<AppHeartbeat> AppHeartbeat { get; set; }
    public DbSet<Shift> Shifts { get; set; }
    public DbSet<ShiftDefaultLead> ShiftDefaultLeads { get; set; }
    public DbSet<ImmCycle> ImmCycles { get; set; }
    public DbSet<ProductType> ProductTypes { get; set; }
    public DbSet<Product> Products { get; set; }
    public DbSet<UnplannedRun> UnplannedRuns { get; set; }
    public DbSet<Order> Orders { get; set; }
    public DbSet<PlanningDefaults> PlanningDefaults { get; set; }
    public DbSet<SecuritySettings> SecuritySettings { get; set; }
    public DbSet<Notification> Notifications { get; set; }
    public DbSet<NotificationSubscription> NotificationSubscriptions { get; set; }
    public DbSet<NotificationSettings> NotificationSettings { get; set; }
    public DbSet<MobileDevice> MobileDevices { get; set; }
    public DbSet<InstallationSettings> InstallationSettings { get; set; }
    public DbSet<ConnectorLicense> ConnectorLicenses { get; set; }
    public DbSet<Material> Materials { get; set; }
    public DbSet<ProductRecipeIngredient> ProductRecipeIngredients { get; set; }
    public DbSet<ShiftTaskRecipeIngredient> ShiftTaskRecipeIngredients { get; set; }
    public DbSet<ShiftPlanDay> ShiftPlanDays { get; set; }
    public DbSet<ShiftPlanItem> ShiftPlanItems { get; set; }
    public DbSet<ShiftImmOperatorAssignment> ShiftImmOperatorAssignments { get; set; }
    public DbSet<ShiftClosure> ShiftClosures { get; set; }
    public DbSet<ShiftClosureEntry> ShiftClosureEntries { get; set; }
    public DbSet<ShiftClosureOutputShare> ShiftClosureOutputShares { get; set; }
    public DbSet<ShiftClosureCorrection> ShiftClosureCorrections { get; set; }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var entry in ChangeTracker.Entries<Template>()
            .Where(e => e.State == EntityState.Modified))
            entry.Entity.UpdatedAt = DateTime.UtcNow;

        foreach (var entry in ChangeTracker.Entries<ShiftTask>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified))
            entry.Entity.UpdatedAt = DateTime.UtcNow;

        return await base.SaveChangesAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Конфигурация Imm
        builder.Entity<Imm>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.InventoryNumber).IsUnique();
            entity.HasOne(e => e.Template).WithMany(t => t.Imms).HasForeignKey(e => e.TemplateId);
        });

        // Конфигурация Mold
        builder.Entity<Mold>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.FormId).IsUnique();
            entity.HasOne(e => e.ProductType)
                  .WithMany(pt => pt.Molds)
                  .HasForeignKey(e => e.ProductTypeId)
                  .OnDelete(DeleteBehavior.SetNull);

            // Совместимые ТПА (PZP-16): many-to-many без класса связи, навигация только у Mold.
            entity.HasMany(e => e.CompatibleImms)
                  .WithMany()
                  .UsingEntity<Dictionary<string, object>>(
                      "MoldCompatibleImms",
                      r => r.HasOne<Imm>().WithMany().HasForeignKey("ImmId").OnDelete(DeleteBehavior.Restrict),
                      l => l.HasOne<Mold>().WithMany().HasForeignKey("MoldId").OnDelete(DeleteBehavior.Cascade),
                      j =>
                      {
                          j.HasKey("MoldId", "ImmId");
                          j.HasIndex("ImmId");
                      });
        });

        // Конфигурация ProductType (PZP-09)
        builder.Entity<ProductType>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Article).IsUnique();
        });
        builder.Entity<ProductType>().ToTable("ProductTypes");

        // Конфигурация Product (PZP-19, ADR-0020): изделие внутри типа; FullArticle уникален в БД.
        builder.Entity<Product>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.ProductType)
                  .WithMany(pt => pt.Products)
                  .HasForeignKey(e => e.ProductTypeId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.FullArticle).IsUnique();
            entity.ToTable("Products");
        });

        // Конфигурация Material (PZP-22): уникальность внутри типа.
        // Регистронезависимый индекс (Type, lower(coalesce(Manufacturer,'')), lower(Name)) — на выражении,
        // EF его не моделирует, создаётся сырым SQL в миграции AddMaterials.
        builder.Entity<Material>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Article).HasMaxLength(MaterialRules.ArticleMaxLength).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(MaterialRules.NameMaxLength).IsRequired();
            entity.Property(e => e.Manufacturer).HasMaxLength(MaterialRules.ManufacturerMaxLength);
            entity.Property(e => e.ColorName).HasMaxLength(MaterialRules.ColorNameMaxLength);
            entity.Property(e => e.ColorCode).HasMaxLength(MaterialRules.ColorCodeMaxLength);
            entity.Property(e => e.Comment).HasMaxLength(MaterialRules.CommentMaxLength);
            entity.HasIndex(e => e.Article).IsUnique();
            entity.HasIndex(e => new { e.Type, e.IsActive });
            entity.ToTable("Materials");
        });

        // BL-36: рецепт изделия — строки-проценты. Cascade нужен для физического удаления
        // изделия без ссылок (исключение мягкого удаления); материал из рецепта не удаляют.
        builder.Entity<ProductRecipeIngredient>(entity =>
        {
            entity.HasKey(e => e.Id);
            // BaseEntity присваивает Guid в конструкторе, поэтому без ValueGeneratedNever EF
            // считает строку, добавленную в коллекцию загруженного изделия, «изменённой» (UPDATE).
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.HasOne(e => e.Product).WithMany(p => p.RecipeIngredients)
                  .HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Material).WithMany()
                  .HasForeignKey(e => e.MaterialId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(e => e.Percent).HasColumnType("numeric(5,2)");
            entity.HasIndex(e => new { e.ProductId, e.MaterialId }).IsUnique();
            entity.ToTable("ProductRecipeIngredients");
        });

        // BL-36: копия рецепта в задании. OriginalMaterialId — материал изделия на момент
        // копирования (аналитика, паспорт партии BL-27); Restrict на оба материала.
        builder.Entity<ShiftTaskRecipeIngredient>(entity =>
        {
            entity.HasKey(e => e.Id);
            // См. комментарий выше: тот же Guid-в-конструкторе, тот же риск UPDATE вместо INSERT.
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.HasOne(e => e.ShiftTask).WithMany(t => t.RecipeIngredients)
                  .HasForeignKey(e => e.ShiftTaskId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Material).WithMany()
                  .HasForeignKey(e => e.MaterialId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.OriginalMaterial).WithMany()
                  .HasForeignKey(e => e.OriginalMaterialId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(e => e.Percent).HasColumnType("numeric(5,2)");
            entity.HasIndex(e => new { e.ShiftTaskId, e.MaterialId }).IsUnique();
            entity.ToTable("ShiftTaskRecipeIngredients");
        });

        // Конфигурация Task
        builder.Entity<Control.Core.Entities.ShiftTask>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Imm).WithMany(i => i.ShiftTasks).HasForeignKey(e => e.ImmId);
            entity.HasOne(e => e.Mold).WithMany(m => m.ShiftTasks).HasForeignKey(e => e.MoldId);
            entity.HasOne(e => e.Personnel).WithMany(p => p.AssignedTasks).HasForeignKey(e => e.PersonnelId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Product).WithMany().HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.ImmId, "IX_ShiftTasks_ImmId");
            // Планы могут пересекаться, но выполняться на ТПА может только одно задание.
            entity.HasIndex(e => e.ImmId, "UX_ShiftTasks_ImmId_Active")
                .IsUnique()
                .HasFilter("\"Status\" IN (2, 5)"); // InProgress, Setup
        });

        // Конфигурация TelemetryStream (справочник потоков, PZP-39)
        builder.Entity<TelemetryStream>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Imm).WithMany(i => i.TelemetryStreams).HasForeignKey(e => e.ImmId).OnDelete(DeleteBehavior.Cascade);
            // Один поток на пару «ТПА + сигнал»; ограничение разрешает гонки конкурентного создания.
            entity.HasIndex(e => new { e.ImmId, e.ParameterName })
                  .IsUnique()
                  .HasDatabaseName("UX_TelemetryStreams_ImmId_ParameterName");
        });

        // Конфигурация Telemetry (компактная модель, PZP-39)
        builder.Entity<Telemetry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Stream).WithMany(s => s.Telemetry).HasForeignKey(e => e.StreamId).OnDelete(DeleteBehavior.Cascade);
            // Естественный ключ измерения: одно значение сигнала ТПА в конкретный момент.
            // Покрывает оконные range-scan'ы и обратный seek carry-in; DESC не нужен (B-tree обратим).
            entity.HasIndex(e => new { e.StreamId, e.Timestamp })
                  .IsUnique()
                  .HasDatabaseName("UX_Telemetry_StreamId_Timestamp");
        });

        // Конфигурация Event
        builder.Entity<Event>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Imm).WithMany(i => i.Events).HasForeignKey(e => e.ImmId);
            entity.HasOne(e => e.Task).WithMany().HasForeignKey(e => e.TaskId).OnDelete(DeleteBehavior.SetNull);
        });
        
        // Настройка имен таблиц (опционально, чтобы были во множественном числе)
        builder.Entity<Imm>().ToTable("Imms");
        builder.Entity<Mold>().ToTable("Molds");
        builder.Entity<Control.Core.Entities.ShiftTask>().ToTable("ShiftTasks", t =>
        {
            // PZP-14: пределы норматива и буфера (дублируют PlanningNormLimits на уровне БД)
            t.HasCheckConstraint("CK_ShiftTasks_PlannedSetupMinutes", "\"PlannedSetupMinutes\" BETWEEN 0 AND 1440");
            t.HasCheckConstraint("CK_ShiftTasks_ReleaseBufferFixedMinutes", "\"ReleaseBufferFixedMinutes\" BETWEEN 0 AND 1440");
            t.HasCheckConstraint("CK_ShiftTasks_ReleaseBufferPercent", "\"ReleaseBufferPercent\" BETWEEN 0 AND 100");
        });
        builder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.Property(e => e.CreatedAt)
                .HasColumnType("timestamp with time zone")
                .HasDefaultValueSql("now()");
            entity.HasIndex(e => new { e.IsActive, e.Role, e.CreatedAt, e.Id });
        });

        // Конфигурация ImmCycle
        builder.Entity<ImmCycle>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.ImmId, e.StartTime });
            entity.HasIndex(e => e.TaskId).HasDatabaseName("IX_ImmCycles_TaskId");
            entity.HasIndex(e => new { e.TaskId, e.EndTime });
            entity.HasOne(e => e.Imm).WithMany().HasForeignKey(e => e.ImmId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Task).WithMany().HasForeignKey(e => e.TaskId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Mold).WithMany().HasForeignKey(e => e.MoldId).OnDelete(DeleteBehavior.SetNull);
            entity.Property(e => e.StartTime).HasColumnType("timestamp with time zone");
            entity.Property(e => e.EndTime).HasColumnType("timestamp with time zone");
            entity.Property(e => e.InjectionStartTime).HasColumnType("timestamp with time zone");
            entity.ToTable("ImmCycles");
        });

        // Идентичность цикла (Number, StartTime) — опора для ЗА-проверки перед открытием
        // строки и защита от дублей на уровне БД (контракт v2, счётчик коннектора легитимно
        // обнуляется между сериями выпуска без разрыва связи, поэтому один Number не уникален).
        builder.Entity<ImmCycle>()
            .HasIndex(e => new { e.ImmId, e.CycleNumber, e.StartTime })
            .IsUnique()
            .HasFilter("\"CycleNumber\" IS NOT NULL")
            .HasDatabaseName("IX_ImmCycles_Imm_CycleNumber_StartTime");

        // Конфигурация ImmStatusHistory
        builder.Entity<ImmStatusHistory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityByDefaultColumn();
            entity.HasIndex(e => new { e.ImmId, e.ChangedAt });
            // MUN-09: обходчик уведомлений раз в 10 с ищет открытые обрывы связи, а история только растёт.
            entity.HasIndex(e => e.Status).HasFilter("\"EndedAt\" IS NULL");
            entity.HasOne(e => e.Imm)
                  .WithMany()
                  .HasForeignKey(e => e.ImmId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.Property(e => e.Status).HasMaxLength(20).IsRequired();
            entity.Property(e => e.ChangedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.EndedAt).HasColumnType("timestamp with time zone");
            entity.ToTable("ImmStatusHistory");
        });

        // Конфигурация AppHeartbeat (single-row sentinel, Id = 1 always)
        builder.Entity<AppHeartbeat>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.LastHeartbeatAt).HasColumnType("timestamp with time zone");
            entity.ToTable("AppHeartbeat");
        });

        // Умолчания планирования (PZP-14, ADR-0015): одна строка, Id = 1, создаётся миграцией
        builder.Entity<PlanningDefaults>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.UpdatedById).OnDelete(DeleteBehavior.SetNull);
            entity.ToTable("PlanningDefaults", t =>
            {
                t.HasCheckConstraint("CK_PlanningDefaults_Singleton", "\"Id\" = 1");
                t.HasCheckConstraint("CK_PlanningDefaults_SetupMinutes", "\"SetupMinutes\" BETWEEN 0 AND 1440");
                t.HasCheckConstraint("CK_PlanningDefaults_ReleaseBufferFixedMinutes", "\"ReleaseBufferFixedMinutes\" BETWEEN 0 AND 1440");
                t.HasCheckConstraint("CK_PlanningDefaults_ReleaseBufferPercent", "\"ReleaseBufferPercent\" BETWEEN 0 AND 100");
                t.HasCheckConstraint("CK_PlanningDefaults_ConflictThresholdMinutes", "\"ConflictThresholdMinutes\" BETWEEN 0 AND 1440");
            });
            entity.HasData(new PlanningDefaults { Id = 1, ConflictThresholdMinutes = Core.Entities.PlanningDefaults.DefaultConflictThresholdMinutes });
        });

        // Настройки безопасности (ADR-0015): по умолчанию действуют строгие правила Identity
        builder.Entity<SecuritySettings>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.UpdatedById).OnDelete(DeleteBehavior.SetNull);
            entity.ToTable("SecuritySettings", t =>
                t.HasCheckConstraint("CK_SecuritySettings_Singleton", "\"Id\" = 1"));
            entity.HasData(new SecuritySettings { Id = 1, AllowWeakPasswords = false });
        });

        // Уведомления (MUN-09): один случай — одна строка на получателя
        builder.Entity<Notification>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.SourceKey).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Text).HasMaxLength(500).IsRequired();
            entity.Property(e => e.OccurredAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.ReadAt).HasColumnType("timestamp with time zone");
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Imm>().WithMany().HasForeignKey(e => e.ImmId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ShiftTask>().WithMany().HasForeignKey(e => e.TaskId).OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(e => new { e.UserId, e.SourceKey }).IsUnique();
            entity.HasIndex(e => e.SourceKey);
            entity.HasIndex(e => new { e.UserId, e.Id });
            entity.HasIndex(e => e.CreatedAt);
            entity.ToTable("Notifications");
        });

        builder.Entity<NotificationSubscription>(entity =>
        {
            entity.HasKey(e => new { e.UserId, e.Type });
            entity.Property(e => e.EnabledAt).HasColumnType("timestamp with time zone");
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.ToTable("NotificationSubscriptions");
        });

        // Настройки уведомлений (ADR-0015): одна строка, Id = 1; CasesFrom проставляет миграция
        builder.Entity<NotificationSettings>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.CasesFrom).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.HasOne<User>().WithMany().HasForeignKey(e => e.UpdatedById).OnDelete(DeleteBehavior.SetNull);
            entity.ToTable("NotificationSettings", t =>
            {
                t.HasCheckConstraint("CK_NotificationSettings_Singleton", "\"Id\" = 1");
                t.HasCheckConstraint("CK_NotificationSettings_RetentionDays", "\"RetentionDays\" BETWEEN 1 AND 365");
                t.HasCheckConstraint("CK_NotificationSettings_SetupOutputThresholdMinutes",
                    "\"SetupOutputThresholdMinutes\" BETWEEN 5 AND 240");
            });
            entity.HasData(new NotificationSettings { Id = 1 });
        });

        // Мобильные устройства (BL-86)
        builder.Entity<MobileDevice>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.KeyHash).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(MobileDevice.NameMaxLength).IsRequired();
            entity.Property(e => e.Model).HasMaxLength(MobileDevice.NameMaxLength).IsRequired();
            entity.Property(e => e.OsVersion).HasMaxLength(MobileDevice.VersionMaxLength).IsRequired();
            entity.Property(e => e.AppVersion).HasMaxLength(MobileDevice.VersionMaxLength).IsRequired();
            entity.Property(e => e.Note).HasMaxLength(MobileDevice.NoteMaxLength).IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.StatusChangedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.SignedInAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.LastSeenAt).HasColumnType("timestamp with time zone");
            entity.HasOne(e => e.RequestedBy).WithMany().HasForeignKey(e => e.RequestedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.StatusChangedBy).WithMany().HasForeignKey(e => e.StatusChangedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.LastUser).WithMany().HasForeignKey(e => e.LastUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.KeyHash).IsUnique();
            entity.ToTable("MobileDevices");
        });

        builder.Entity<InstallationSettings>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            // ID задаётся извне (INSTALLATION_ID): ни HasData, ни gen_random_uuid().
            entity.Property(e => e.InstallationId).ValueGeneratedNever();
            entity.ToTable("InstallationSettings", t =>
            {
                t.HasCheckConstraint("CK_InstallationSettings_Singleton", "\"Id\" = 1");
                t.HasCheckConstraint("CK_InstallationSettings_NotEmpty",
                    "\"InstallationId\" <> '00000000-0000-0000-0000-000000000000'");
            });
        });

        builder.Entity<ConnectorLicense>(entity =>
        {
            entity.ToTable("ConnectorLicenses");
            entity.HasKey(e => e.ConnectorType);
            entity.Property(e => e.ConnectorType).HasMaxLength(50);
            entity.Property(e => e.Token).HasColumnType("text").IsRequired();
            entity.Property(e => e.UploadedById).HasMaxLength(450);
        });

        // Конфигурация UnplannedRun (PZP-04)
        builder.Entity<UnplannedRun>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Imm).WithMany().HasForeignKey(e => e.ImmId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AssignedTask).WithMany().HasForeignKey(e => e.AssignedTaskId).OnDelete(DeleteBehavior.SetNull);
            entity.Property(e => e.StartTime).HasColumnType("timestamp with time zone");
            entity.Property(e => e.ClosedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.AssignedAt).HasColumnType("timestamp with time zone");
            // Partial-индекс: поиск открытого эпизода ТПА (крошечный, только открытые)
            entity.HasIndex(e => e.ImmId).HasFilter("\"ClosedAt\" IS NULL").HasDatabaseName("IX_UnplannedRuns_Imm_Open");
            entity.ToTable("UnplannedRuns");
        });

        // Partial-индекс на ImmCycles под агрегат деривации и счётчик дашборда
        builder.Entity<ImmCycle>()
            .HasIndex(e => new { e.ImmId, e.EndTime })
            .HasFilter("\"TaskId\" IS NULL")
            .HasDatabaseName("IX_ImmCycles_Imm_Orphan");

        // Конфигурация Order (PZP-05, ADR-0009)
        builder.Entity<Order>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Product)
                  .WithMany()
                  .HasForeignKey(e => e.ProductId)
                  .OnDelete(DeleteBehavior.Restrict);   // использованное изделие физически не удаляют
            entity.Property(e => e.OrderDate).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DueDate).HasColumnType("timestamp with time zone");
            entity.HasIndex(e => e.Number);              // Number НЕ уникален (решение п.2) — обычный индекс
            entity.ToTable("Orders");
        });

        // Связь ShiftTask → Order (1:N, OrderId nullable)
        builder.Entity<Control.Core.Entities.ShiftTask>()
            .HasOne(t => t.Order)
            .WithMany(o => o.Tasks)
            .HasForeignKey(t => t.OrderId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.Entity<Control.Core.Entities.ShiftTask>()
            .HasIndex(t => t.OrderId);                   // под Σ-агрегацию прогресса

        // Старшие по умолчанию привязаны к позиции, а не к пересоздаваемой строке Shift.
        builder.Entity<ShiftDefaultLead>(entity =>
        {
            entity.HasKey(e => e.Position);
            entity.Property(e => e.Position).ValueGeneratedNever();
            entity.Property(e => e.ShiftLeadId).IsRequired();
            entity.HasOne(e => e.ShiftLead).WithMany()
                  .HasForeignKey(e => e.ShiftLeadId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.ShiftLeadId);
            entity.ToTable("ShiftDefaultLeads", t =>
                t.HasCheckConstraint("CK_ShiftDefaultLeads_Position", "\"Position\" >= 1"));
        });

        // План смен и интервалы назначения литейщиков (PZP-32).
        builder.Entity<ShiftPlanDay>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.HasIndex(e => e.ShiftDate).IsUnique();
            entity.ToTable("ShiftPlanDays");
        });

        builder.Entity<ShiftPlanItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.StartAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(e => e.EndAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(e => e.TimeZoneId).HasMaxLength(100).IsRequired();
            entity.HasOne(e => e.Day).WithMany(d => d.Items)
                  .HasForeignKey(e => e.ShiftPlanDayId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ShiftLead).WithMany()
                  .HasForeignKey(e => e.ShiftLeadId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.ShiftPlanDayId, e.Position }).IsUnique();
            entity.ToTable("ShiftPlanItems", t =>
            {
                t.HasCheckConstraint("CK_ShiftPlanItems_Position", "\"Position\" >= 1");
                t.HasCheckConstraint("CK_ShiftPlanItems_StartAtUtc_EndAtUtc", "\"StartAtUtc\" < \"EndAtUtc\"");
            });
        });

        builder.Entity<ShiftImmOperatorAssignment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.AssignedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UnassignedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.HasOne(e => e.ShiftPlanItem).WithMany(i => i.OperatorAssignments)
                  .HasForeignKey(e => e.ShiftPlanItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Imm).WithMany()
                  .HasForeignKey(e => e.ImmId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Operator).WithMany()
                  .HasForeignKey(e => e.OperatorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.CreatedBy).WithMany()
                  .HasForeignKey(e => e.CreatedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.UpdatedBy).WithMany()
                  .HasForeignKey(e => e.UpdatedById).OnDelete(DeleteBehavior.Restrict);
            entity.ToTable("ShiftImmOperatorAssignments", t =>
            {
                t.HasCheckConstraint("CK_ShiftImmOperatorAssignments_Slot", "\"Slot\" IN (1, 2)");
                t.HasCheckConstraint("CK_ShiftImmOperatorAssignments_UnassignedAt",
                    "\"UnassignedAt\" IS NULL OR \"UnassignedAt\" >= \"AssignedAt\"");
            });
        });

        // Сменный рапорт (PZP-31): рабочие значения и снимок — только типизированные колонки.
        builder.Entity<ShiftClosure>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.ClosedAt).HasColumnType("timestamp with time zone");
            entity.HasOne(e => e.ShiftPlanItem).WithOne(i => i.Closure)
                  .HasForeignKey<ShiftClosure>(e => e.ShiftPlanItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.CreatedBy).WithMany()
                  .HasForeignKey(e => e.CreatedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ClosedBy).WithMany()
                  .HasForeignKey(e => e.ClosedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.ShiftPlanItemId).IsUnique();
            entity.ToTable("ShiftClosures", t =>
            {
                t.HasCheckConstraint("CK_ShiftClosures_State_Audit",
                    "(\"State\" = 0 AND \"ClosedAt\" IS NULL AND \"ClosedById\" IS NULL) OR " +
                    "(\"State\" = 1 AND \"ClosedAt\" IS NOT NULL AND \"ClosedById\" IS NOT NULL)");
            });
        });

        builder.Entity<ShiftClosureEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.HasOne(e => e.ShiftClosure).WithMany(c => c.Entries)
                  .HasForeignKey(e => e.ShiftClosureId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ShiftTask).WithMany()
                  .HasForeignKey(e => e.ShiftTaskId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Imm).WithMany()
                  .HasForeignKey(e => e.ImmId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.ShiftClosureId, e.ShiftTaskId }).IsUnique();
            entity.Property(e => e.NormPartWeightGrams).HasColumnType("numeric");
            entity.Property(e => e.ActualPartWeightGrams).HasColumnType("numeric");
            entity.Property(e => e.PlannedMaterialWeightGrams).HasColumnType("numeric(18,2)");
            entity.Property(e => e.PackagingPlaces).HasColumnType("numeric(18,2)");
            entity.ToTable("ShiftClosureEntries", t =>
            {
                t.HasCheckConstraint("CK_ShiftClosureEntries_ActualPartWeightGrams",
                    "\"ActualPartWeightGrams\" IS NULL OR \"ActualPartWeightGrams\" > 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_PlannedFullCycleSeconds",
                    "\"PlannedFullCycleSeconds\" IS NULL OR \"PlannedFullCycleSeconds\" > 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_ManualFullCycleSeconds",
                    "\"ManualFullCycleSeconds\" IS NULL OR \"ManualFullCycleSeconds\" > 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_TaskPackagingUnit",
                    "\"TaskPackagingUnit\" IS NULL OR \"TaskPackagingUnit\" > 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_ActualPackagingUnit",
                    "\"ActualPackagingUnit\" IS NULL OR \"ActualPackagingUnit\" > 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_PackagingPlaces",
                    "\"PackagingPlaces\" IS NULL OR \"PackagingPlaces\" >= 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_ManualGoodQuantity",
                    "\"ManualGoodQuantity\" IS NULL OR \"ManualGoodQuantity\" >= 0");
                t.HasCheckConstraint("CK_ShiftClosureEntries_ManualDefectQuantity",
                    "\"ManualDefectQuantity\" IS NULL OR \"ManualDefectQuantity\" >= 0");
            });
        });

        builder.Entity<ShiftClosureOutputShare>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.IntervalStartUtc).HasColumnType("timestamp with time zone");
            entity.Property(e => e.IntervalEndUtc).HasColumnType("timestamp with time zone");
            entity.HasOne(e => e.ShiftClosureEntry).WithMany(e => e.OutputShares)
                  .HasForeignKey(e => e.ShiftClosureEntryId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Operator).WithMany()
                  .HasForeignKey(e => e.OperatorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new
            {
                e.ShiftClosureEntryId, e.IntervalStartUtc, e.IntervalEndUtc, e.OperatorId
            }).IsUnique();
            entity.ToTable("ShiftClosureOutputShares", t =>
            {
                t.HasCheckConstraint("CK_ShiftClosureOutputShares_SlotAtIntervalStart",
                    "\"SlotAtIntervalStart\" IN (1, 2)");
                t.HasCheckConstraint("CK_ShiftClosureOutputShares_Quantity", "\"Quantity\" >= 0");
            });
        });

        builder.Entity<ShiftClosureCorrection>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.ChangedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.ChangesJson).HasColumnType("jsonb");
            entity.HasOne(e => e.ShiftClosure).WithMany(c => c.Corrections)
                  .HasForeignKey(e => e.ShiftClosureId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ChangedBy).WithMany()
                  .HasForeignKey(e => e.ChangedById).OnDelete(DeleteBehavior.Restrict);
            entity.ToTable("ShiftClosureCorrections");
        });
    }
}