using Autofac;
using Autofac.Core;
using Autofac.Extras.DynamicProxy;
using Castle.DynamicProxy;
using TaskTracker.Core.Utilities.Interceptors;
using Microsoft.AspNetCore.Http;
using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Bussiness.Abstract;
using TaskTracker.Bussiness.Concrete;
using TaskTracker.Core.DataAccess.EfCore.UnitOfWork;
using TaskTracker.Core.Utilities.Security.Jwt;
using TaskTracker.DataAccess.Abstract;
using TaskTracker.DataAccess.Concrete.EfCore;

namespace TaskTracker.Bussiness.DependencyResolvers.Autofac
{
    public class AutofacBusinessModule : Module
    {
        protected override void Load(ContainerBuilder builder)
        {
            builder.RegisterType<UnitOfWork>()
                .As<IUnitOfWork>()
                .InstancePerLifetimeScope();

            builder.RegisterType<UserManager>()
                .As<IUserService>()
                .InstancePerLifetimeScope();

            builder.RegisterType<EfUserDal>()
                .As<IUserDal>()
                .InstancePerLifetimeScope();

            builder.RegisterType<AuthManager>()
                .As<IAuthService>()
                .InstancePerLifetimeScope();

            builder.RegisterType<PasswordHashService>()
                .As<IPasswordHashService>()
                .InstancePerLifetimeScope();

            builder.RegisterType<IdentityNormalizer>()
                .As<IIdentityNormalizer>()
                .SingleInstance();

            builder.RegisterType<JwtHelper>()
                .As<ITokenHelper>()
                .InstancePerLifetimeScope();

            builder.RegisterType<EmailManager>()
                .As<IEmailService>()
                .InstancePerLifetimeScope();

            builder.RegisterType<HttpContextAccessor>()
                .As<IHttpContextAccessor>()
                .SingleInstance();

            builder.RegisterType<TaskRequestManager>().As<ITaskRequestService>().InstancePerLifetimeScope();

            builder.RegisterType<EfTaskShareDal>().As<ITaskShareDal>().InstancePerLifetimeScope();

            builder.RegisterType<EfTaskRequestDal>().As<ITaskRequestDal>().InstancePerLifetimeScope();
            builder.RegisterType<EfSubTaskDal>().As<ISubTaskDal>().InstancePerLifetimeScope();
            builder.RegisterType<EfTaskCollaborationDal>().As<ITaskCollaborationDal>().InstancePerLifetimeScope();
            builder.RegisterType<EfWorkspaceDal>().As<IWorkspaceDal>().InstancePerLifetimeScope();
            builder.RegisterType<EfTaskMlDatasetDal>().As<ITaskMlDatasetDal>().InstancePerLifetimeScope();
            builder.RegisterType<TaskMlDatasetManager>().As<ITaskMlDatasetService>().InstancePerLifetimeScope();
            builder.RegisterType<EfTaskMlPredictionDal>().As<ITaskMlPredictionDal>().InstancePerLifetimeScope();
            builder.RegisterType<TaskMlPredictionManager>().As<ITaskMlPredictionService>().InstancePerLifetimeScope();
            builder.RegisterType<TaskMlFeatureExtractor>().As<ITaskMlFeatureExtractor>().SingleInstance();
            builder.RegisterType<PrivacyManager>().As<IPrivacyService>().InstancePerLifetimeScope();
            builder.RegisterType<PersonalDataExportManager>().As<IPersonalDataExportService>().InstancePerLifetimeScope();
            builder.RegisterType<PersonalDataExportProcessor>().As<IPersonalDataExportProcessor>().InstancePerLifetimeScope();
            builder.RegisterType<ProductAnalyticsManager>().As<IProductAnalyticsService>().InstancePerLifetimeScope();





            var assembly = System.Reflection.Assembly.GetExecutingAssembly();

            builder.RegisterAssemblyTypes(assembly)
                .AsImplementedInterfaces()
                .EnableInterfaceInterceptors(new ProxyGenerationOptions
                {
                    Selector = new AspectInterceptorSelector()
                })
                .InstancePerLifetimeScope();





            //base.Load(builder);
        }


    }
}
