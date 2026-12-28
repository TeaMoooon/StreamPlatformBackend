using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StreamPlatformBackend.Services.Seo;

namespace StreamPlatformBackend.Controllers
{
    [ApiController]
    [EnableRateLimiting("seo")]
    public class SeoController : ControllerBase
    {
        private readonly ISeoDocumentService _seo;

        public SeoController(ISeoDocumentService seo)
        {
            _seo = seo;
        }

        [HttpGet("/sitemap.xml")]
        public async Task<IActionResult> Sitemap(CancellationToken cancellationToken)
        {
            var origin = _seo.ResolveOrigin(Request);
            var xml = await _seo.BuildSitemapAsync(origin, cancellationToken);
            return Content(xml, "application/xml; charset=utf-8");
        }

        [HttpGet("/robots.txt")]
        public IActionResult Robots()
        {
            var origin = _seo.ResolveOrigin(Request);
            return Content(_seo.BuildRobots(origin, _seo.AllowIndexing), "text/plain; charset=utf-8");
        }
    }
}
