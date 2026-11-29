using Application.Abstractions.Authentication;
using Application.Abstractions.Features;
using Application.Abstractions.Messaging;
using Application.Abstractions.Roles;
using Application.Behaviours;
using Application.Services.Authentication;
using Application.Services.Messages;
using Application.Services.Notifications;
using Application.Services.Billing;
using Application.Services.Features;
using Application.Services.Owners;
using Application.Services.Roles;
using Application.Services.SiteTelemetry;
using Application.Services.Stores;
using Application.Features.WebCatalog.Public;
using Domain.Entities.Stores;
using Domain.Entities.Tenants;
using Domain.Interfaces.Services.Authentication;
using Domain.Interfaces.Services.Billing;
using Domain.Interfaces.Services.Owners;
using Domain.Interfaces.Services.Stores;
using Domain.Interfaces.Services.Tenants;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace Application
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
        {
            var assembly = typeof(DependencyInjection).Assembly;
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssembly(assembly);
                cfg.AddOpenBehavior(typeof(UnitOfWorkBehaviour<,>));
            });
            services.AddValidatorsFromAssembly(assembly);

            services.AddAutoMapper(Assembly.GetExecutingAssembly());
            services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

            //services.AddScoped<IApplicationRoleGenerator, ApplicationRoleGenerator>();

            services.AddScoped<IAuthenticationService, AuthenticationService>();
            services.AddScoped<ICreateTenantService, CreateTenantService>();
            services.AddScoped<IUpdateTenantService, UpdateTenantService>();
            services.AddScoped<IStoreRoleFeatureGenerator, StoreRoleFeatureGenerator>();

            services.AddScoped<IVisibleRoleService, VisibleRoleService>();
            services.AddScoped<IRoleFilter, RoleFilter>();

            services.AddScoped<IGetStoreByIdService, GetStoreByIdService>();
            services.AddScoped<IStoreSessionRevocationService, StoreSessionRevocationService>();
            services.AddScoped<ICreateStoreService, CreateStoreService>();
            // register-service: ONE owner+store creation flow shared by the public registration and
            // the Gestor owner-create. It never commits — each handler owns its single save.
            services.AddScoped<IRegisterService, RegisterService>();
            services.AddScoped<IAllowedFeaturesService, AllowedFeaturesService>();

            services.AddScoped<ICreateOwnerService, CreateOwnerService>();

            services.AddScoped<IBillingService, BillingService>();

            // owner-welcome-message: greets a brand new owner in their own chat conversation. Scoped,
            // because it borrows the request's ApplicationDbContext through IMessageRepository.
            // Callers MUST invoke it AFTER their single SaveChanges — see IOwnerWelcomeMessageService.
            services.AddScoped<IOwnerWelcomeMessageService, OwnerWelcomeMessageService>();

            // owner-registration-notification: tells the SuperAdmin an owner just registered. Scoped,
            // for the same reason as the greeting above — it borrows the request's
            // ApplicationDbContext through INotificationRepository. Callers MUST invoke it AFTER
            // their single SaveChanges — see IOwnerRegistrationNotificationService.
            services.AddScoped<IOwnerRegistrationNotificationService, OwnerRegistrationNotificationService>();

            // site-funnel-metrics: the two events only the server can know — a completed
            // registration and a successful authentication. Scoped, because it borrows the
            // request's ApplicationDbContext through ISiteEventRepository, and it commits its own
            // unit of work. Callers MUST invoke it AFTER their own single SaveChanges — see
            // ISiteEventRecorder.
            services.AddScoped<ISiteEventRecorder, SiteEventRecorder>();

            // Authentication: bind settings from config
            services.Configure<AuthenticationSettings>(
                configuration.GetSection(AuthenticationSettings.SectionName));
            services.AddScoped<IHashPasswordService, Argon2idHashPasswordService>();

            // public-catalog-static-pages: pre-generated indexable HTML per public catalog
            // (/catalog/<slug>). The writer is filesystem-only; the generator reads the store and its
            // branding; the regenerator is the best-effort trigger the save flows call; the sitemap
            // writer (T7) keeps the discovery index — sitemap.xml/robots.txt — in the shared volume.
            services.Configure<CatalogStaticPageOptions>(
                configuration.GetSection(CatalogStaticPageOptions.SectionName));
            services.AddScoped<ICatalogStaticPageWriter, CatalogStaticPageWriter>();
            services.AddScoped<ICatalogStaticPageSitemapWriter, CatalogStaticPageSitemapWriter>();
            services.AddScoped<ICatalogStaticPageGenerator, CatalogStaticPageGenerator>();
            services.AddScoped<ICatalogStaticPageRegenerator, CatalogStaticPageRegenerator>();
            // T6: full regeneration pass over every published catalog; the API host runs it at
            // startup (backfill) and whenever the SPA shell changes (every frontend deploy).
            services.AddScoped<ICatalogStaticPageSynchronizer, CatalogStaticPageSynchronizer>();

            return services;
        }
    }
}
