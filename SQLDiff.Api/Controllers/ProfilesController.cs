using System;
using Microsoft.AspNetCore.Mvc;
using SQLDiff.Api.Models;
using SQLDiff.Api.Services;

namespace SQLDiff.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ProfilesController : ControllerBase
    {
        private readonly ProfileService _profileService;

        public ProfilesController(ProfileService profileService)
        {
            _profileService = profileService;
        }

        [HttpGet]
        public IActionResult GetAll()
        {
            var data = _profileService.GetAll();
            data.Profiles = PublicProfiles(data.Profiles);
            return Ok(data);
        }

        [HttpPost]
        public IActionResult SaveProfile([FromBody] ConnectionProfileDto profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.Name))
            {
                return BadRequest("Profile name is required.");
            }

            var updatedList = _profileService.SaveProfile(profile);
            return Ok(PublicProfiles(updatedList));
        }

        [HttpDelete("{id}")]
        public IActionResult DeleteProfile(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return BadRequest("Profile ID is required.");
            }

            var updatedList = _profileService.DeleteProfile(id);
            return Ok(PublicProfiles(updatedList));
        }


        private static System.Collections.Generic.List<ConnectionProfileDto> PublicProfiles(System.Collections.Generic.List<ConnectionProfileDto> profiles)
        {
            foreach (var profile in profiles)
            {
                profile.Config.Password = "";
                profile.Config.CredentialProfileId = profile.RememberPassword ? profile.Id : null;
            }
            return profiles;
        }

        [HttpPost("recents")]
        public IActionResult AddRecent([FromBody] RecentConnectionDto recent)
        {
            if (recent == null || string.IsNullOrWhiteSpace(recent.Server))
            {
                return BadRequest("Recent connection server is required.");
            }

            var updatedRecents = _profileService.AddRecent(recent);
            return Ok(updatedRecents);
        }
    }
}
