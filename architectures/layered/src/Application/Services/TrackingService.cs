using LayeredArchitecture.Domain.Entities;

namespace LayeredArchitecture.Application.Services;

// Stands in for DeepSORT (utils/VIS_utils.py's VISPRO.track) with the part of its job the fusion
// step depends on: keeping a vessel's track ID from frame to frame. Each detection goes to the
// track whose last box it overlaps most (intersection over union), best overlaps first. A
// detection that overlaps no free track enough starts a new one, and a track that finds no
// detection is dropped once it has gone unmatched for more than MaxMissedFrames frames in a row.
//
// There is no motion model, no appearance re-identification (DeepSORT's ckpt.t7), and no
// counterpart to the paper's anti-occlusion logic, so a vessel hidden for longer than that
// comes back under a new ID.
//
// It also keeps the trailing window of past positions (VISPRO's Vis_tra), because trajectory
// matching compares paths rather than single points. Registered per request, like AISPRO.
public sealed class TrackingService
{
    private const double MinOverlap = 0.3;
    private const int MaxMissedFrames = 3;

    // Matched to the AIS side's window so both trajectories cover the same span.
    private static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(2);

    private readonly List<VisualTrack> _history = [];
    private readonly List<TrackState> _tracks = [];
    private int _nextId = 1;

    public VisualFrame Track(IReadOnlyList<DetectionBox> detections, DateTimeOffset timestamp)
    {
        var ids = AssignTrackIds(detections);
        var current = detections.Select((box, index) => new VisualTrack(ids[index], box)).ToList();

        _history.AddRange(current);
        _history.RemoveAll(track => track.Box.Timestamp < timestamp - HistoryWindow);

        return new VisualFrame(current, _history.ToList());
    }

    private int[] AssignTrackIds(IReadOnlyList<DetectionBox> detections)
    {
        var ids = new int[detections.Count];
        var matched = new HashSet<TrackState>();
        var pairs = (
            from track in _tracks
            from index in Enumerable.Range(0, detections.Count)
            let overlap = Overlap(track.Last, detections[index])
            where overlap >= MinOverlap
            orderby overlap descending
            select (Track: track, Index: index)).ToList();

        foreach (var (track, index) in pairs)
        {
            if (ids[index] != 0 || !matched.Add(track))
            {
                continue;
            }

            track.Last = detections[index];
            track.Missed = 0;
            ids[index] = track.Id;
        }

        foreach (var track in _tracks)
        {
            if (!matched.Contains(track))
            {
                track.Missed++;
            }
        }

        _tracks.RemoveAll(track => track.Missed > MaxMissedFrames);

        for (var index = 0; index < detections.Count; index++)
        {
            if (ids[index] == 0)
            {
                var track = new TrackState(_nextId++, detections[index]);
                _tracks.Add(track);
                ids[index] = track.Id;
            }
        }

        return ids;
    }

    private static double Overlap(DetectionBox a, DetectionBox b)
    {
        var width = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        var height = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        if (width <= 0 || height <= 0)
        {
            return 0;
        }

        var intersection = width * height;
        return intersection / ((a.Width * a.Height) + (b.Width * b.Height) - intersection);
    }

    private sealed class TrackState(int id, DetectionBox last)
    {
        public int Id { get; } = id;
        public DetectionBox Last { get; set; } = last;
        public int Missed { get; set; }
    }
}
