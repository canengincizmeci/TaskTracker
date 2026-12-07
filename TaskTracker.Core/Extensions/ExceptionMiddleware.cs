using Microsoft.AspNetCore.Localization;
using System.Globalization;
using TaskTracker.Core.Localization;
using Microsoft.AspNetCore.Http;
using FluentValidation;

namespace TaskTracker.Core.Extensions
{
    public class ExceptionMiddleware
    {
        private RequestDelegate _next;

        public ExceptionMiddleware(RequestDelegate next)
        {
            _next = next;
        }

        public async Task InvokeAsync(HttpContext httpContext)
        {
            try
            {
                await _next(httpContext);
            }
            catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
            {
                if (!httpContext.Response.HasStarted)
                    httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
            catch (Exception e)
            {
                await HandleExceptionAsync(httpContext, e);
            }
        }

        private Task HandleExceptionAsync(HttpContext httpContext, Exception e)
        {
            httpContext.Response.ContentType = "application/json";
            var turkish = ApplicationLanguage.IsTurkish(httpContext.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name
                ?? CultureInfo.CurrentUICulture.Name);
            if (e is ValidationException validation)
            {
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                return httpContext.Response.WriteAsync(ValidationErrorDetails.Create(httpContext, validation.Errors).ToString());
            }

            httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return httpContext.Response.WriteAsync(new ErrorDetails
            {
                StatusCode = httpContext.Response.StatusCode,
                Message = turkish ? "Sunucu hatası." : "Internal Server Error"
            }.ToString());
        }

    }
}
