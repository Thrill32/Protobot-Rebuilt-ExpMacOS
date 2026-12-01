using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.Linq;
using System;

namespace Protobot {
    public class Screw : ConnectingPart {
        public float ScrewLength => GetComponent<MeshFilter>().sharedMesh.bounds.size.z - 0.087f;

        public override bool CanFormConnection => holeDetector.TargetHoleFound;

        internal override bool AcceptsHole(HoleCollider hole) {
            var entry = hole.ScrewEntry;
            if (entry == null) return true;
            var axis = entry.transform.forward;
            var offset = transform.position - entry.FrontFace;
            return Vector3.Dot(transform.forward, axis) > .9999f &&
                Vector3.ProjectOnPlane(offset, axis).sqrMagnitude <= Shaft.SeatTolerance * Shaft.SeatTolerance &&
                Vector3.Dot(offset, axis) >= -Shaft.SeatTolerance &&
                Vector3.Dot(transform.position - hole.FrontFace, axis) < ScrewLength - Shaft.SeatTolerance;
        }

        public override HoleDetector CreateHoleDetector() {
            var detector = HoleDetector.Create(transform, ScrewLength, HoleCollider.HoleType.Threaded);
            detector.transform.position -= (transform.forward * ScrewLength/2);
            return detector;
        }
        public override List<GameObject> GetAttachedParts() {
            if (CanFormConnection) {
                var orderedHoles = holeDetector.GetOrderedHoles();

                bool connect = false;
                HoleCollider screwEntry = null;
                float stackFace = 0;

                List<GameObject> attachedParts = new List<GameObject>();

                //iterate backwards through the ordered holes to find the lowest threaded hole
                for (int i = orderedHoles.Count - 1; i >= 0; i--) {
                    var hole = orderedHoles[i];
                    if (holeDetector.IsTargetHole(hole) && AcceptsHole(hole)) {
                        connect = true;
                        screwEntry ??= hole.ScrewEntry;
                    }

                    if (!connect) continue;
                    if (screwEntry != null && hole.holeData.part != screwEntry.holeData.part) {
                        // The head clamps an uninterrupted stack against the outside of the jaw.
                        float center = Vector3.Dot(hole.transform.position - screwEntry.FrontFace, screwEntry.transform.forward);
                        float near = center - hole.WorldHalfDepth;
                        if (near < -Shaft.SeatTolerance || near > stackFace + Shaft.SeatTolerance) continue;
                        stackFace = Mathf.Max(stackFace, center + hole.WorldHalfDepth);
                    }
                    attachedParts.Add(hole.holeData.part);
                }

                if (screwEntry != null && Vector3.Dot(transform.position - screwEntry.FrontFace, screwEntry.transform.forward) >
                    stackFace + Shaft.SeatTolerance) attachedParts.RemoveAll(part => part != screwEntry.holeData.part);
                return attachedParts.Distinct().ToList();

            }
            
            return null;
        }

        /// <summary>
        /// Returns the list of attached parts given a custom a position and direction
        /// </summary>
        public List<GameObject> GetAttachedParts(Vector3 position, Vector3 direction) {
            List<GameObject> attachedParts = new List<GameObject>();

            var hits = GetRaycastHits(position, direction);

            for (int i = 0; i < hits.Length; i++) {
                var hit = hits[i];

                if (hit.collider.CompareTag("HoleCollider"))
                    attachedParts.Add(hit.transform.parent.gameObject);
            }

            return attachedParts;
        }


        private RaycastHit[] GetRaycastHits(Vector3 position, Vector3 direction) {
            Ray lowRay = new Ray(position + (direction * 0.1f), -direction);
            return Physics.RaycastAll(lowRay, ScrewLength);
        }

        private RaycastHit[] GetOrderedHoleHits(Func<Transform, bool> ignore = null) {
            return GetRaycastHits(transform.position, transform.forward)
                .Where(hit => hit.collider.TryGetComponent<HoleCollider>(out _) && !hit.collider.gameObject.IsDeleted() &&
                    (ignore == null || !ignore(hit.collider.transform)))
                .OrderBy(hit => Vector3.Distance(hit.point, transform.position))
                .ToArray();
        }

        public Vector3 GetLowestPoint(Func<Transform, bool> ignore = null) {
            var hits = GetOrderedHoleHits(ignore);
            CollaborationScene.Read(gameObject);
            foreach (var hit in hits) CollaborationScene.Read(hit.collider.gameObject);
            return hits.Length > 0 ? GetExitPoint(hits[hits.Length - 1].collider) : transform.position;
        }

        public Vector3 FindLowestPoint(int attachedPartsIndex) {
            var hits = GetOrderedHoleHits();
            return attachedPartsIndex >= 0 && attachedPartsIndex < hits.Length
                ? GetExitPoint(hits[attachedPartsIndex].collider) : transform.position;
        }

        private Vector3 GetExitPoint(Collider hole) {
            var ray = new Ray(transform.position - transform.forward * ScrewLength, transform.forward);
            return hole.Raycast(ray, out var hit, ScrewLength) ? hit.point : transform.position;
        }
    }
}
