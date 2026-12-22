using System.Collections.Generic;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.Core.Tests.Common;

public class DomainTestComplexModel : DomainTestModel
{
    public DomainTestModel Data { get; set; }
    public List<DomainTestModel> DataList { get; set; }
    public List<string> List { get; set; }
}
