using System.Net.Mime;
using Microsoft.AspNetCore.Mvc;

namespace Musx.Api.OpenApi;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
internal sealed class ProducesProblemAttribute : ProducesResponseTypeAttribute
{
    public ProducesProblemAttribute(int statusCode)
        : base(typeof(ProblemDetails), statusCode, MediaTypeNames.Application.ProblemJson)
    {
    }
}
