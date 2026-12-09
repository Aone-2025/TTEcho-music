using System.Collections.Generic;

internal class ApiResult
{
	public int Status;

	public Dictionary<string, object> Body;

	public string Error = "";

	public bool Ok => Body != null;
}
