namespace SIDH_Api.DTOs
{
    /// <summary>
    /// Uniform result envelope returned by the service layer so controllers can
    /// map a single object to the correct HTTP status and body.
    /// </summary>
    public class ServiceResult<T>
    {
        public bool Success { get; set; }

        public string Message { get; set; } = string.Empty;

        public T? Data { get; set; }

        public int StatusCode { get; set; } = StatusCodes.Status200OK;

        public static ServiceResult<T> Ok(T data, string message = "Success") => new()
        {
            Success = true,
            Data = data,
            Message = message,
            StatusCode = StatusCodes.Status200OK
        };

        public static ServiceResult<T> Fail(string message, int statusCode = StatusCodes.Status400BadRequest) => new()
        {
            Success = false,
            Message = message,
            StatusCode = statusCode
        };
    }
}
