using Newtonsoft.Json;
using System;
using System.Text.Json.Serialization;
using System.Collections.Generic;
using System.Text;

namespace TaskTracker.Core.Extensions
{
    public class ErrorDetails
    {
        [JsonPropertyName("Message")] public string? Message { get; set; }
        [JsonPropertyName("Code")] public string? Code { get; set; }
        [JsonPropertyName("StatusCode")] public int StatusCode { get; set; }
        public override string ToString()
        {
            return JsonConvert.SerializeObject(this);
        }
    }
}
