using System.ComponentModel.DataAnnotations;

namespace Mso.Api.Endpoints;

public interface IValidatedRequest
{
}

internal static class RequestValidationFilter
{
    public static EndpointFilterDelegate Create(
        EndpointFilterFactoryContext factoryContext,
        EndpointFilterDelegate next)
    {
        var requestIndexes = factoryContext.MethodInfo.GetParameters()
            .Select((parameter, index) => (parameter, index))
            .Where(item => typeof(IValidatedRequest).IsAssignableFrom(item.parameter.ParameterType))
            .Select(item => item.index)
            .ToArray();

        return async invocationContext =>
        {
            foreach (var index in requestIndexes)
            {
                if (invocationContext.Arguments[index] is not IValidatedRequest request)
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["request"] = ["O corpo da solicitação é obrigatório."]
                    });

                var validationResults = new List<ValidationResult>();
                if (!Validator.TryValidateObject(
                        request,
                        new ValidationContext(request),
                        validationResults,
                        validateAllProperties: true))
                {
                    var errors = validationResults
                        .SelectMany(result => result.MemberNames.DefaultIfEmpty("request")
                            .Select(member => new { Member = member, Message = result.ErrorMessage ?? "Valor inválido." }))
                        .GroupBy(error => error.Member)
                        .ToDictionary(
                            group => group.Key,
                            group => group.Select(error => error.Message).ToArray());

                    return Results.ValidationProblem(errors);
                }
            }

            return await next(invocationContext);
        };
    }
}
