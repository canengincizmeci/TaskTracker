using Castle.DynamicProxy;
using FluentValidation;
using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Core.CrossCuttingConcerns.Validation;
using TaskTracker.Core.Utilities.Interceptors;
using TaskTracker.Core.Extensions;

namespace TaskTracker.Bussiness.Aspects.Autofac
{
    public class ValidationAspect: MethodInterception
    {

        private Type _validatorType;
        public ValidationAspect(Type validatorType)
        {

            if (!typeof(IValidator).IsAssignableFrom(validatorType))
            {
                throw new System.Exception("Bu bir doğrulama sınıfı değil");
            }

            _validatorType = validatorType;
        }
        protected override void OnBefore(IInvocation invocation)
        {
            var validator = (IValidator)Activator.CreateInstance(_validatorType)!;
            var parameters = invocation.Method.GetParameters();
            for (var index = 0; index < parameters.Length; index++)
            {
                if (!validator.CanValidateInstancesOfType(parameters[index].ParameterType)) continue;
                var entity = invocation.Arguments[index];
                if (entity is null)
                    throw ValidationFieldError.CreateException([new("Request", "") { ErrorCode = "required" }]);
                ValidationTool.Validate(validator, entity);
            }
        }





    }
}
