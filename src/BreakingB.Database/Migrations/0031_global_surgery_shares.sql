-- The shares of the global surgical package (relative value file, positions 107 to 115; Claims Processing Manual,
-- chapter 12, 40.4): preoperative, intraoperative and postoperative care, as fractions. Rows loaded before this
-- migration have none, and the rules that need them say so until the release is loaded again.
ALTER TABLE ref.rate_pfs
  ADD pre_op numeric CHECK (pre_op BETWEEN 0 AND 1),
  ADD intra_op numeric CHECK (intra_op BETWEEN 0 AND 1),
  ADD post_op numeric CHECK (post_op BETWEEN 0 AND 1);
