using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace FixtureManagement.Server.Models
{
    public class Pitch
    {
        public Guid Id { get; set; }
        [Display(Name = "Pitch")]
        [JsonPropertyName("title")]
        public string Name { get; set; } = "";
        public int DisplayOrder { get; set; }

        // Pitch allocation (Settings → Pitch allocation). Columns added by SchemaUpgrade.
        /// <summary>False for pitches never allocated automatically (e.g. the Stadium).</summary>
        public bool CanAllocate { get; set; } = true;
        /// <summary>Without floodlights, games must finish by sunset.</summary>
        public bool Floodlit { get; set; }
        /// <summary>Games of each size the pitch holds at once; null = that size can't be played there.</summary>
        public int? Games3v3 { get; set; }
        public int? Games5v5 { get; set; }
        public int? Games7v7 { get; set; }
        public int? Games9v9 { get; set; }
        public int? Games11v11 { get; set; }
        ////Navigation properties
        //public List<TUFixture> Fixtures { get; set; }

    }
}

